// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Services.Gps.Tdcp;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>What was learnt on a field, and the local plane its places are in.</summary>
public sealed record FieldMemory(FieldLearning Learning, LocalPlane Plane);

/// <summary>
/// What the GPS cycle learns and the host loop keeps in files (<see cref="SteerMemoryKeeper"/>): the open field's own
/// steering corrections and the RTK bridge's exams; and the receiver's raw data for the bridge, which arrives on the network's
/// thread. Each of them has its own lock.
/// </summary>
public sealed class SteerMemory
{
    private volatile FieldMemory? _field;

    /// <summary>The open field's corrections; null: no field, or Easy Drive.</summary>
    public FieldMemory? Field { get => _field; set => _field = value; }

    public BridgeExams Exams { get; } = new();

    private volatile ForwardMemory? _forward;
    /// <summary>The tractor's front as it was left, of the vehicle profile in use; null until it is read.</summary>
    public ForwardMemory? Forward { get => _forward; set => _forward = value; }

    /// <summary>The movement from the receiver's raw carrier phase.</summary>
    public TdcpEngine Tdcp { get; } = new();
}
