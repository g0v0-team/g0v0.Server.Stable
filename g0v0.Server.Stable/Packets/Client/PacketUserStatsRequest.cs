// Copyright (c) GooGuTeam. License under MIT License. See LICENSE in the project root for license information.

using g0v0.Server.Stable.Attributes;
using g0v0.Server.Stable.Objects.Players;

namespace g0v0.Server.Stable.Packets.Client;

/// <summary>
/// C85 USER_STATS_REQUEST. Payload members are declared in wire order.
/// </summary>
/// <remarks>
/// Stable resets the online users panel's game-mode filter to the requesting player's own mode whenever
/// it receives its own USER_STATS, so the requester must be excluded from the response.
/// </remarks>
[OsuPacket(85, allowRestrict: true)]
public class PacketUserStatsRequest : IClientPacket
{
    /// <summary>
    /// Gets or sets the payload value. IdList16: ushort count followed by signed 32-bit user IDs.
    /// </summary>
    public int[] UserIds { get; set; } = [];

    /// <inheritdoc />
    public Task<IPacket[]> Handle(IPlayer player, IPacketFacade facade)
    {
        IPacket[] packets = UserIds.Distinct().Select(facade.PlayerManager.GetPlayer)
            .Where(target => target != null && target.Id != player.Id && !target.IsRestricted)
            .Select(target => (IPacket)target!.GetStats()).ToArray();
        return Task.FromResult(packets);
    }
}