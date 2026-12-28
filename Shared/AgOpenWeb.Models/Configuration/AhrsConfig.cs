// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;

namespace AgOpenWeb.Models.Configuration;

/// <summary>
/// AHRS/IMU configuration settings.
/// Part of ConfigurationStore, persisted with profile.
/// Runtime sensor values are in SensorState (not persisted).
/// </summary>
public class AhrsConfig : SettingsObject
{
    private double _rollZero;
    public double RollZero
    {
        get => _rollZero;
        set => Set(ref _rollZero, value);
    }

    private double? _rollZeroTurned;
    /// <summary>
    /// The roll zero as it was measured by turning round on one spot, null when it never was or another was set since.
    /// Nobody sets it by itself: the automatic tuning trusts such a zero more, also after it moved <see cref="RollZero"/>.
    /// </summary>
    public double? RollZeroTurned
    {
        get => _rollZeroTurned;
        set => SetProperty(ref _rollZeroTurned, value is >= -30 and <= 30 ? value : null);
    }

    private double? _rollZeroLearnt;
    /// <summary>
    /// The roll zero the automatic tuning was sure of after a day's work. It counts only while <see cref="RollZero"/> still is the
    /// same: whoever sets another one makes it void.
    /// </summary>
    public double? RollZeroLearnt
    {
        get => _rollZeroLearnt;
        set => SetProperty(ref _rollZeroLearnt, value is >= -30 and <= 30 ? value : null);
    }

    private double _rollFilter;
    public double RollFilter
    {
        get => _rollFilter;
        set => Set(ref _rollFilter, value);
    }

    private double _fusionWeight;
    public double FusionWeight
    {
        get => _fusionWeight;
        set => Set(ref _fusionWeight, value);
    }

    private bool _isRollInvert;
    public bool IsRollInvert
    {
        get => _isRollInvert;
        set => SetProperty(ref _isRollInvert, value);
    }

    private double _forwardCompensation;
    public double ForwardCompensation
    {
        get => _forwardCompensation;
        set => Set(ref _forwardCompensation, value);
    }

    private double _reverseCompensation;
    public double ReverseCompensation
    {
        get => _reverseCompensation;
        set => Set(ref _reverseCompensation, value);
    }

    private bool _isAutoSteerAuto = true;
    public bool IsAutoSteerAuto
    {
        get => _isAutoSteerAuto;
        set => SetProperty(ref _isAutoSteerAuto, value);
    }

    // IsReverseOn duplicated Connections.ReverseDetection, never read (#125).

    private bool _isDualAsIMU;
    public bool IsDualAsIMU
    {
        get => _isDualAsIMU;
        set => SetProperty(ref _isDualAsIMU, value);
    }

    // AutoSwitchDualFixOn / AutoSwitchDualFixSpeed / AlarmStopsAutoSteer were duplicates
    // of Connections.AutoDualFix / DualSwitchSpeed / RtkLostAction, never read (#112).
}
