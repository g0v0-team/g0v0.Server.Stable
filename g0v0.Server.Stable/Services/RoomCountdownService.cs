// Copyright (c) GooGuTeam. License under MIT License. See LICENSE in the project root for license information.

using g0v0.Server.Stable.Manager;
using g0v0.Server.Stable.Objects.Rooms;
using g0v0.Server.Stable.Packets;

namespace g0v0.Server.Stable.Services;

/// <summary>Runs cancellable room reminders and delayed starts without detached background tasks.</summary>
/// <param name="rooms">The live room registry.</param>
/// <param name="chats">The chat transport for countdown announcements.</param>
/// <param name="clock">The clock used by timers.</param>
/// <param name="logger">Countdown diagnostics.</param>
public sealed class RoomCountdownService(
    IRoomManager rooms,
    IChatServer chats,
    TimeProvider clock,
    ILogger<RoomCountdownService> logger) : BackgroundService
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(IRoom Room, bool Start), Countdown> _timers = [];

    /// <summary>Starts or replaces a reminder or a delayed match start for one exact room.</summary>
    /// <param name="room">The exact room instance.</param>
    /// <param name="seconds">The positive delay in seconds.</param>
    /// <param name="startMatch">Whether expiry starts gameplay.</param>
    /// <returns>The initial announcement for the command reply.</returns>
    public string Schedule(IRoom room, int seconds, bool startMatch)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);

        lock (_lock)
        {
            _timers[(room, startMatch)] = new Countdown(clock.GetUtcNow().AddSeconds(seconds), seconds);
        }

        return FormatAnnouncement(seconds, startMatch);
    }

    /// <summary>Cancels both reminders and delayed starts in the exact room.</summary>
    /// <param name="room">The exact room instance.</param>
    public void Cancel(IRoom room)
    {
        lock (_lock)
        {
            _timers.Remove((room, false));
            _timers.Remove((room, true));
        }
    }

    /// <summary>Processes due countdowns after rechecking room identity and cancellation under the room lock.</summary>
    /// <param name="cancellationToken">The shutdown token.</param>
    /// <returns>A task representing the sweep.</returns>
    public async Task SweepAsync(CancellationToken cancellationToken = default)
    {
        await rooms.ExpireTournamentRoomsAsync(cancellationToken).ConfigureAwait(false);
        await SweepCountdownsAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Allow for scheduler jitter in the final seconds without scanning retained rooms more often.
            const int ticksPerSecond = 4;
            using PeriodicTimer timer = new(TimeSpan.FromSeconds(1) / ticksPerSecond, clock);
            int ticks = 0;

            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                if (++ticks == ticksPerSecond)
                {
                    ticks = 0;
                    await SweepAsync(stoppingToken).ConfigureAwait(false);
                }
                else
                {
                    await SweepCountdownsAsync(stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            lock (_lock)
            {
                _timers.Clear();
            }
        }
    }

    private static string FormatAnnouncement(int seconds, bool startMatch)
    {
        int minutes = seconds / 60;
        int remainder = seconds % 60;
        string minuteText = minutes == 1 ? "1 minute" : FormattableString.Invariant($"{minutes} minutes");
        string secondText = remainder == 1 ? "1 second" : FormattableString.Invariant($"{remainder} seconds");
        string duration = minutes == 0 ? secondText : remainder == 0 ? minuteText : $"{minuteText} and {secondText}";
        return startMatch ? $"Match starts in {duration}" : $"Countdown ends in {duration}";
    }

    private async Task SweepCountdownsAsync(CancellationToken cancellationToken)
    {
        KeyValuePair<(IRoom Room, bool Start), Countdown>[] snapshot;

        lock (_lock)
        {
            if (_timers.Count == 0)
            {
                return;
            }

            snapshot = _timers.ToArray();
        }

        foreach (KeyValuePair<(IRoom Room, bool Start), Countdown> timer in snapshot)
        {
            IRoom room = timer.Key.Room;

            if (!ReferenceEquals(rooms.GetRoom(room.MatchId), room) || room.IsDisposed)
            {
                Cancel(room);
                continue;
            }

            if (timer.Value.DueSeconds(clock.GetUtcNow(), timer.Key.Start) is null)
            {
                continue;
            }

            await room.RoomLock.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                if (!ReferenceEquals(rooms.GetRoom(room.MatchId), room) || room.IsDisposed)
                {
                    Cancel(room);
                    continue;
                }

                // Waiting for the room lock can span multiple ticks. Only announce the current second.
                if (timer.Value.DueSeconds(clock.GetUtcNow(), timer.Key.Start) is not { } seconds)
                {
                    continue;
                }

                lock (_lock)
                {
                    if (!_timers.TryGetValue(timer.Key, out Countdown? current) || !ReferenceEquals(current, timer.Value))
                    {
                        continue;
                    }

                    if (timer.Key.Start && room.InProgress)
                    {
                        _timers.Remove(timer.Key);
                        continue;
                    }

                    if (seconds == 0)
                    {
                        _timers.Remove(timer.Key);
                    }
                    else
                    {
                        _timers[timer.Key] = current with { LastSeconds = seconds };
                    }
                }

                if (seconds > 0)
                {
                    string message = timer.Key.Start && seconds == 2 ? "Good luck, have fun!" : FormatAnnouncement(seconds, timer.Key.Start);
                    await chats.SendBotMessageAsync(room.Channel, message).ConfigureAwait(false);
                }
                else if (timer.Key.Start && room.Host is { } host)
                {
                    if (room.Slots.Any(slot => slot.Status == SlotStatus.Ready))
                    {
                        await room.StartAsync(host).ConfigureAwait(false);
                    }

                    await chats.SendBotMessageAsync(room.Channel, room.InProgress ? "The match has started!" : "Could not start the match; check the beatmap and player states.").ConfigureAwait(false);
                }
                else if (!timer.Key.Start)
                {
                    await chats.SendBotMessageAsync(room.Channel, "Countdown finished").ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Countdown failed in Stable room {RoomId}.", room.RoomId);
            }
            finally
            {
                room.RoomLock.Release();
            }
        }
    }

    private sealed record Countdown(DateTimeOffset Deadline, int LastSeconds)
    {
        internal int? DueSeconds(DateTimeOffset now, bool startMatch)
        {
            int seconds = (int)Math.Ceiling((Deadline - now).TotalSeconds);

            if (seconds <= 0)
            {
                return 0;
            }

            bool milestone = seconds % 60 == 0 || seconds is 30 or 10 or 5 or 4 or 3 or 2 || (seconds == 1 && !startMatch);
            return milestone && seconds < LastSeconds ? seconds : null;
        }
    }
}