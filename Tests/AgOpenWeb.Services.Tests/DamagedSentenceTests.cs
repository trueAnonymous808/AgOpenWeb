// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Services.Gps;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// Sentences as a loose plug, a worn cable or a firmware with a number it could not work out send them ("nan" is what an
/// Arduino prints). Whatever comes, no exception, and nothing gets through that is no place, no angle or no speed.
/// </summary>
[TestFixture]
public class DamagedSentenceTests
{
    private static readonly string[] Good =
    {
        "PANDA,123519.00,4707.0380,N,01931.0000,E,4,12,0.7,120.4,1.0,4.3,1802,-12,3,0.4",
        "PAOGI,123519.00,4707.0380,N,01931.0000,E,4,12,0.7,120.4,1.0,4.3,180.25,-1.25,3.1,0.4",
        "KSXT,20261225123519.00,19.516666,47.117300,120.4,180.25,-1.25,180.2,8.0,0.1,3,3,18,20,1.1,2.2,3.3,0.1,0.2,0.3,1.0,",
        "GNGGA,123519.00,4707.0380,N,01931.0000,E,4,12,0.7,120.4,M,40.0,M,1.0,0001",
        "GNVTG,180.2,T,,M,4.3,N,8.0,K,A",
        "GNHPR,123519.00,180.25,-1.25,0.0,4,20,1.0,0001",
    };

    private static byte[] Line(string body)
    {
        byte sum = 0;
        foreach (char c in body) sum ^= (byte)c;
        return Encoding.ASCII.GetBytes($"${body}*{sum:X2}\r\n");
    }

    private static string? Wrong(in VehicleState s)
    {
        if (!(Math.Abs(s.Latitude) <= 90) || !(Math.Abs(s.Longitude) <= 180)) return $"place {s.Latitude}, {s.Longitude}";
        if (!(Math.Abs(s.Heading) <= 720) || !double.IsFinite(s.HeadingRadians)) return $"heading {s.Heading}";
        if (!(Math.Abs(s.ImuHeading) <= 720)) return $"IMU heading {s.ImuHeading}";
        if (!(Math.Abs(s.Roll) <= 180)) return $"roll {s.Roll}";
        if (!(s.Speed >= 0 && s.Speed < 150)) return $"speed {s.Speed}";
        if (!double.IsFinite(s.Pitch + s.YawRate + s.Altitude + s.Hdop)) return $"pitch {s.Pitch}, yaw rate {s.YawRate}, altitude {s.Altitude}, hdop {s.Hdop}";
        if (double.IsInfinity(s.DifferentialAge)) return $"age {s.DifferentialAge}";
        if (s.FixQuality is < 0 or > 9) return $"fix {s.FixQuality}";
        return null;
    }

    [Test]
    public void A_field_that_is_no_number_never_gets_through([Range(0, 5)] int which,
        [Values("nan", "NaN", "-nan", "inf", "Infinity", "-Infinity", "ovf", "", "-", "1e308", "-99999", "4294967296", "99999999", "*")] string value)
    {
        int fields = Good[which].Split(',').Length;
        for (int f = 1; f < fields; f++)
        {
            var parts = Good[which].Split(',');
            parts[f] = value;
            var state = new VehicleState();
            NmeaParserServiceFast.TryParseIntoState(Line(string.Join(",", parts)), ref state, new ConfigurationStore(), new NmeaEpochAssembler(), out var result);
            if (result == NmeaParseResult.Accepted) Assert.That(Wrong(state), Is.Null, $"field {f} = '{value}' of {Good[which]}");
        }
    }

    [Test]
    public void No_dual_heading_out_of_a_heading_that_is_none()
    {
        var state = new VehicleState();
        Assert.That(NmeaParserServiceFast.ParseIntoState(Line(Good[1].Replace("180.25", "nan").Replace("-1.25", "nan")), ref state, new ConfigurationStore()), Is.True);
        Assert.That(state.HasDualHeading, Is.False, "as with an empty field: the operator is told that the dual heading is missing");
        Assert.That(state.RollValid, Is.False);
        Assert.That(state.Latitude, Is.EqualTo(47.1173).Within(1e-4), "the place is still good");
    }

    [Test]
    public void A_module_packet_of_any_bytes_is_taken_without_an_exception_and_gives_no_impossible_angle()
    {
        var rnd = new Random(7);
        int[] pgns = { 253, 250, 211, 178, 221, 240 };
        var summary = new AgOpenWeb.Services.SmartSteering.ImuSummary();
        for (int i = 0; i < 200_000; i++)
        {
            var d = new byte[rnd.Next(6, 40)];
            rnd.NextBytes(d);
            d[0] = 0x80; d[1] = 0x81;
            d[3] = (byte)pgns[rnd.Next(pgns.Length)];
            if (d[3] == 240) d[2] = AgOpenWeb.Services.Isobus.IsobusTaskControllerService.TaskControllerSource;
            if (rnd.Next(2) == 0) d[4] = (byte)(d.Length - 6);
            string bytes = Convert.ToHexString(d);
            if (AgOpenWeb.Services.AutoSteer.PgnBuilder.TryParseSteerData(d, out var steer))
            {
                if (steer.HasImuRoll) Assert.That(Math.Abs(steer.ImuRoll), Is.LessThanOrEqualTo(180), bytes);
                if (steer.HasImuHeading) Assert.That(Math.Abs(steer.ImuHeading), Is.LessThanOrEqualTo(720), bytes);
            }
            if (AgOpenWeb.Services.AutoSteer.PgnBuilder.TryParseImuData(d, out double heading, out double roll))
                Assert.That(Math.Abs(roll) <= 180 && Math.Abs(heading) <= 720, bytes);
            AgOpenWeb.Services.AutoSteer.PgnBuilder.TryParseSensorData(d, out _);
            AgOpenWeb.Services.AutoSteer.AutoSteerService.TryParseHardwareMessage(d, out _, out _, out _);
            AgOpenWeb.Services.Isobus.IsobusTaskControllerService.TryParseHeartbeat(d, out _, out _, out _, out _);
            if (d[3] == 178) summary.Parse(d, i);
        }
    }

    [Test]
    public void Anything_at_all_is_taken_without_an_exception()
    {
        var rnd = new Random(5);
        var config = new ConfigurationStore();
        var epochs = new NmeaEpochAssembler();
        var state = new VehicleState();
        int accepted = 0;
        for (int i = 0; i < 200_000; i++)
        {
            string body = Good[rnd.Next(Good.Length)];
            var chars = body.ToCharArray().ToList();
            for (int k = rnd.Next(4); k > 0; k--)
            {
                int at = rnd.Next(chars.Count);
                switch (rnd.Next(5))
                {
                    case 0: chars[at] = (char)rnd.Next(32, 127); break;
                    case 1: chars.RemoveAt(at); break;
                    case 2: chars.Insert(at, ",.-0123456789NSnaif"[rnd.Next(19)]); break;
                    case 3: chars.RemoveRange(at, Math.Min(rnd.Next(30), chars.Count - at)); if (chars.Count == 0) chars.Add('P'); break;
                    default: chars.InsertRange(at, Good[rnd.Next(Good.Length)].Skip(rnd.Next(20)).Take(rnd.Next(60))); break;
                }
            }
            byte[] line = Line(new string(chars.ToArray()));
            if (rnd.Next(20) == 0) line = line.Take(rnd.Next(line.Length)).ToArray();
            NmeaParserServiceFast.TryParseIntoState(line, ref state, config, epochs, out var result);
            if (result != NmeaParseResult.Accepted) continue;
            accepted++;
            if (Wrong(state) is { } wrong) Assert.Fail($"{wrong} out of {Encoding.ASCII.GetString(line)}");
        }
        Assert.That(accepted, Is.GreaterThan(20_000));
    }
}
