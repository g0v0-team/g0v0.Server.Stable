// Copyright (c) GooGuTeam. License under MIT License. See LICENSE in the project root for license information.

using g0v0.Server.Common.Database.Models;
using g0v0.Server.Common.Database.Repository;

namespace g0v0.Server.Stable.Tests.Manager;

internal sealed class FakeMultiplayerEventRepository : IMultiplayerEventRepository
{
    private readonly List<MultiplayerEvent> _events = [];

    public IReadOnlyList<MultiplayerEvent> Events => _events;

    public Task AddEvent(MultiplayerEvent multiplayerEvent)
    {
        multiplayerEvent.Id = _events.Count + 1;
        _events.Add(multiplayerEvent);
        return Task.CompletedTask;
    }
}