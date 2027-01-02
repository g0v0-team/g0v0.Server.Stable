// Copyright (c) GooGuTeam. License under MIT License. See LICENSE in the project root for license information.

using g0v0.Server.Common.Database.Models;
using g0v0.Server.Stable.Manager;
using g0v0.Server.Stable.Objects.Players;
using g0v0.Server.Stable.Objects.Rooms;
using g0v0.Server.Stable.Packets.Client;

namespace g0v0.Server.Stable.Tests.Manager;

public partial class RoomManagerTests
{
    [Test]
    public async Task RoomLifecycleRecordsEvents()
    {
        Player host = Player(1);
        Player guest = Player(2);
        IRoom room = await CreateAsync(host);
        await SendAsync(guest, new PacketJoinMatch { MatchId = room.MatchId });

        await CommandAsync(host, room, "host", "#2");
        await CommandAsync(guest, room, "kick", "#1");
        await SendAsync(guest, new PacketPartMatch());

        IReadOnlyList<MultiplayerEvent> events = _eventRepository.Events;
        Assert.That(
            events.Select(e => e.EventType),
            Is.EqualTo(["room_created", "player_joined", "player_joined", "host_changed", "player_kicked", "player_left", "room_disbanded"]));
        Assert.That(events.Select(e => e.UserId).ToArray(), Is.EqualTo(new int?[] { 1, 1, 2, 2, 1, 2, 2 }));
        Assert.That(events.Select(e => e.RoomId), Is.All.EqualTo(room.RoomId));
    }

    [Test]
    public async Task GameplayRecordsStartedAndCompleted()
    {
        Player host = Player(1);
        IRoom room = await CreateAsync(host);
        long playlistItemId = room.CurrentItem!.ID;

        await SendAsync(host, new PacketMatchReady());
        await SendAsync(host, new PacketMatchStart());

        MultiplayerEvent started = _eventRepository.Events[^1];
        Assert.Multiple(() =>
        {
            Assert.That(started.EventType, Is.EqualTo("game_started"));
            Assert.That(started.PlaylistItemId, Is.EqualTo(playlistItemId));
            Assert.That(started.EventDetail, Is.EqualTo("{\"room_type\":\"head_to_head\"}"));
        });

        await SendAsync(host, new PacketMatchComplete());

        MultiplayerEvent completed = _eventRepository.Events[^1];
        Assert.Multiple(() =>
        {
            Assert.That(completed.EventType, Is.EqualTo("game_completed"));
            Assert.That(completed.PlaylistItemId, Is.EqualTo(playlistItemId));
            Assert.That(completed.UserId, Is.Null);
        });
    }

    [Test]
    public async Task LastPlayerLeavingDuringPlayRecordsAbortedGame()
    {
        Player host = Player(1);
        IRoom room = await CreateAsync(host);
        long playlistItemId = room.CurrentItem!.ID;

        await SendAsync(host, new PacketMatchReady());
        await SendAsync(host, new PacketMatchStart());
        await SendAsync(host, new PacketPartMatch());

        IReadOnlyList<MultiplayerEvent> events = _eventRepository.Events;
        Assert.That(
            events.Select(e => e.EventType),
            Is.EqualTo(["room_created", "player_joined", "game_started", "player_left", "game_aborted", "room_disbanded"]));
        Assert.That(events[^2].PlaylistItemId, Is.EqualTo(playlistItemId));
    }

    [Test]
    public async Task TeamVersusGameRecordsTeamMapping()
    {
        Player host = Player(1);
        Player guest = Player(2);
        IRoom room = await CreateAsync(host);
        await CommandAsync(host, room, "set", "2");
        await SendAsync(guest, new PacketJoinMatch { MatchId = room.MatchId });
        await CommandAsync(host, room, "team", "#2", "blue");
        await SendAsync(host, new PacketMatchReady());
        await SendAsync(host, new PacketMatchStart());

        MultiplayerEvent started = _eventRepository.Events.Single(e => string.Equals(e.EventType, "game_started", StringComparison.Ordinal));
        Assert.That(started.EventDetail, Is.EqualTo("{\"room_type\":\"team_versus\",\"teams\":{\"1\":\"red\",\"2\":\"blue\"}}"));
    }

    [Test]
    public async Task StartingRoundRegistersScoreReferencesForPlayingPlayers()
    {
        (Player host, Player guest, IRoom room) = await PairAsync();
        long playlistItemId = room.CurrentItem!.ID;
        await SendAsync(host, new PacketMatchReady());
        await SendAsync(host, new PacketMatchStart());

        RoomScoreReference? hostReference = await _rooms.TakeScoreReferenceAsync(host, 11);
        RoomScoreReference? guestReference = await _rooms.TakeScoreReferenceAsync(guest, 11);

        Assert.Multiple(() =>
        {
            Assert.That(hostReference, Is.EqualTo(new RoomScoreReference(room.RoomId, playlistItemId)));
            Assert.That(guestReference, Is.EqualTo(new RoomScoreReference(room.RoomId, playlistItemId)));
        });
        Assert.That(await _rooms.TakeScoreReferenceAsync(host, 11), Is.Null);
    }

    [Test]
    public async Task ScoreReferenceRequiresMatchingBeatmapAndExpires()
    {
        (Player host, _, IRoom room) = await PairAsync();
        long playlistItemId = room.CurrentItem!.ID;
        await SendAsync(host, new PacketMatchReady());
        await SendAsync(host, new PacketMatchStart());

        Assert.That(await _rooms.TakeScoreReferenceAsync(host, 22), Is.Null);
        Assert.That(await _rooms.TakeScoreReferenceAsync(host, 11), Is.EqualTo(new RoomScoreReference(room.RoomId, playlistItemId)));

        await SendAsync(host, new PacketMatchReady());
        await SendAsync(host, new PacketMatchStart());
        _clock.UtcNow += TimeSpan.FromMinutes(16);
        Assert.That(await _rooms.TakeScoreReferenceAsync(host, 11), Is.Null);
    }
}