// Copyright (c) GooGuTeam. License under MIT License. See LICENSE in the project root for license information.

using System.Runtime.InteropServices;

namespace g0v0.Server.Stable.Manager;

/// <summary>
/// Identifies the room and playlist item that a submitted score was played in.
/// </summary>
/// <param name="RoomId">The persistent room identifier.</param>
/// <param name="PlaylistItemId">The persistent playlist item identifier.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct RoomScoreReference(long RoomId, long PlaylistItemId);