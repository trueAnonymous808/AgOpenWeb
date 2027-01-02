// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using AgOpenWeb.Services.Configurator;
using AgOpenWeb.Services.Isobus;
using AgOpenWeb.Services.Network;
using AgOpenWeb.Services.Serial;
using AgOpenWeb.Services.Update;

namespace AgOpenWeb.RemoteWiring;

/// <summary>
/// AgIO's windows for the page (js/agio.js, over POST /agio): the module configurator, the ISOBUS task controller, the
/// UDP monitor, the serial ports and their monitor; and the program's own update (js/update.js). Looking is for every screen; doing something only for the one that holds control.
/// </summary>
public sealed class AgIoRemote
{
    private readonly ModuleConfigurator _configurator;
    private readonly TaskControllerProcess _isobus;
    private readonly UdpMonitor _monitor;
    private readonly SerialLinks _serial;
    private readonly ProgramUpdate _update;
    private readonly KeptHopper _hopper;

    public AgIoRemote(ModuleConfigurator configurator, TaskControllerProcess isobus, UdpMonitor monitor, SerialLinks serial, ProgramUpdate update, KeptHopper hopper)
    {
        _configurator = configurator;
        _isobus = isobus;
        _monitor = monitor;
        _serial = serial;
        _update = update;
        _hopper = hopper;
    }

    /// <summary>What the page may ask without control.</summary>
    public static bool OnlyLooks(string what) => what is "cfg.look" or "iso.look" or "udp.look" or "com.look" or "upd.look";

    /// <summary>The reply, or null when there is no such thing to do (or it cannot be done now).</summary>
    public object? Handle(string what, string arg)
    {
        int number = int.TryParse(arg.Split('|')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
        switch (what)
        {
            case "cfg.look": return _configurator.Look(number);
            case "cfg.stop": _configurator.Stop(); return true;
            case "cfg.reply": _configurator.Reply(arg == "1"); return true;
            case "iso.look": return _isobus.Look(number);
            case "iso.start": _isobus.Start(); return true;
            case "iso.stop": _isobus.Stop(); return true;
            case "iso.check": _isobus.Check(); return true;
            case "iso.update": _isobus.Update(); return true;
            case "iso.choose":
                string[] p = arg.Split('|', 3);   // adapter | channel | address
                _isobus.Choose(p[0], p.Length > 1 && int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out int c) ? c : 1, p.Length > 2 ? p[2] : null);
                return true;
            case "udp.look": return _monitor.Look(number, arg.EndsWith("|nmea", StringComparison.Ordinal));
            case "upd.look": return _update.Look();
            case "upd.check": return _update.Check();
            case "upd.get": return _update.Get();
            case "upd.stick": return _update.FromStick();
            case "upd.back": return _update.Back();
            case "upd.drop": return _update.Drop();
            case "com.look": return _serial.Look();
            case "com.set":   // use|port|baud|on, and |terminal for the implement's
                string[] s = arg.Split('|');
                return s.Length is 4 or 5 && int.TryParse(s[2], NumberStyles.None, CultureInfo.InvariantCulture, out int baud)
                    && _serial.Set(s[0], s[1], baud, s[3] == "1", s.Length == 5 ? s[4] : "");
            case "com.rate":   // in kg/ha
                return double.TryParse(arg, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double rate) && _serial.SetRate(rate);
            case "com.fill":   // what is in the hopper, in kg; nothing: not known
                if (!(arg.Length == 0 ? _serial.Fill(null) : double.TryParse(arg, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double kg) && _serial.Fill(kg))) return false;
                _ = _hopper.Keep();
                return true;
            case "com.channel": return _serial.SetFrequency(arg);
            case "com.watch":   // from|port|baud: opens the port, so it is not for looking only
                string[] m = arg.Split('|');
                return m.Length == 3 && int.TryParse(m[2], NumberStyles.None, CultureInfo.InvariantCulture, out int speed) ? _serial.Watch(number, m[1], speed) : null;
            default:
                return what.StartsWith("cfg.", StringComparison.Ordinal) && _configurator.Start(what[4..], arg) ? true : null;
        }
    }
}
