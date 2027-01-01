// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AgOpenWeb.Services;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.Headland;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Logging;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tram;
using AgOpenWeb.ViewModels;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.State;
using AgOpenWeb.Desktop.Services;
using AgOpenWeb.Services.Threading;

namespace AgOpenWeb.Desktop.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddAgOpenWebServices(this IServiceCollection services)
    {
        // Configure structured logging
        services.AddLogging(builder =>
        {
            builder.AddConsole();
            builder.AddDebug();
            builder.AddProvider(new InMemoryLoggerProvider());
            builder.SetMinimumLevel(LogLevel.Debug);
        });

        // The services every head registers the same way (BackendServices, in Shared); what
        // follows is this platform's own.
        services.AddBackendServices();

        services.AddSingleton<ILocalNetworkInfoProvider, SystemLocalNetworkInfoProvider>();
        // One watcher for network changes; UDP, NTRIP and the bug report outbox subscribe (#385).
        services.AddSingleton<AgOpenWeb.Services.Network.INetworkWatcher, AgOpenWeb.Services.Network.NetworkWatcher>();

        // ISOBUS virtual terminal for the VT card; not registered while it is switched off
        // (FeatureSwitches): no terminal, no gateway browsing, and the cards never show.
        if (AgOpenWeb.Models.FeatureSwitches.VirtualTerminal)
            services.AddSingleton<IVirtualTerminalService, AgOpenWeb.VirtualTerminal.VirtualTerminalService>();

        // The serial ports: a Teensy on USB in the module configurator, and a receiver, modules or radio on a cable (SerialLinks)
        services.AddSingleton(new AgOpenWeb.Services.Configurator.HostSerialPorts(
            () => System.IO.Ports.SerialPort.GetPortNames().Distinct().OrderBy(p => p, StringComparer.Ordinal).ToArray(), RebootTeensy,
            (port, baud) => new AgOpenWeb.Desktop.Services.DesktopSerialPort(port, baud),
            port => AgOpenWeb.Services.Configurator.HostSerialPorts.IsCable(port, WindowsDevice(port))));

        // Battery service — per-platform reader (Windows P/Invoke, macOS pmset,
        // Linux /sys/class/power_supply). Reports Unavailable on machines with
        // no battery so the strip icon hides itself.
        services.AddSingleton<IBatteryService, AgOpenWeb.Desktop.Services.DesktopBatteryService>();

        return services;
    }

    private static string? WindowsDevice(string port)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var ports = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
            return ports?.GetValueNames().FirstOrDefault(n => port.Equals(ports.GetValue(n) as string, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    // A Teensy running a sketch with USB serial restarts into its bootloader when its port is opened at 134 baud.
    private static bool RebootTeensy(string port)
    {
        try
        {
            using var p = new System.IO.Ports.SerialPort(port, 134);
            p.Open();
            Thread.Sleep(100);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Wire up services that need cross-references after the container is built.
    /// Call this after building the service provider.
    /// </summary>
    public static void WireUpServices(this IServiceProvider serviceProvider)
    {
        // Wire AutoSteerService into UdpCommunicationService for zero-copy GPS processing
        var udpService = serviceProvider.GetRequiredService<IUdpCommunicationService>() as UdpCommunicationService;
        var autoSteerService = serviceProvider.GetRequiredService<IAutoSteerService>();

        udpService?.SetAutoSteerService(autoSteerService);
    }
}
