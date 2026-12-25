// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AgOpenWeb.RemoteServer;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>Full access beside the screen in control: a phone that operates the program while the
/// cab's screen keeps the seat, the deadman and the failsafe.</summary>
[TestFixture]
public class FullAccessTests
{
    private const string CabKey = "0123456789abcdef0123456789abcdef", PhoneKey = "fedcba9876543210fedcba9876543210";
    private ControlAuthority _a = null!;
    private Guid _cab, _phone;
    private List<string> _revoked = null!, _handsOff = null!;

    [SetUp]
    public void TwoScreens()
    {
        _a = new ControlAuthority();
        _cab = Guid.NewGuid(); _phone = Guid.NewGuid();
        _revoked = new(); _handsOff = new();
        _a.Revoked += _revoked.Add;
        _a.HandsOff += _handsOff.Add;
        _a.Acquire(_cab, "Browser");
        _a.Introduce(_cab, CabKey, "Tablet");
        _a.Introduce(_phone, PhoneKey, "Phone");
    }

    private void LetPhoneIn() { _a.Ask(_phone, "Phone"); Assert.That(_a.Allow(_cab, _phone), Is.True); }

    [Test]
    public void A_phone_operates_only_after_the_operator_let_it_in()
    {
        Assert.That(_a.HoldsFresh(_phone), Is.False, "an observer");
        _a.Ask(_phone, "Phone");
        Assert.That(_a.HoldsFresh(_phone), Is.False, "asking gives nothing");
        Assert.That(_a.Snapshot().Asking.Single().Name, Is.EqualTo("Phone"));
        Assert.That(_a.Allow(_phone, _phone), Is.False, "it can't let itself in");
        Assert.That(_a.Allow(_cab, Guid.NewGuid()), Is.False, "nobody who did not ask");
        Assert.That(_a.Allow(_cab, _phone), Is.True);
        Assert.That(_a.HoldsFresh(_phone) && _a.HoldsFresh(_cab), Is.True, "both operate");
        Assert.That(_a.IsHolder(_cab), Is.True, "the cab keeps the seat");
        Assert.That(_a.Snapshot().Asking, Is.Empty);
    }

    [Test]
    public void A_phone_let_in_before_needs_no_asking_until_it_is_taken_back()
    {
        LetPhoneIn();
        _a.Drop(_phone);
        var again = Guid.NewGuid();
        _a.Introduce(again, PhoneKey, "Phone");
        Assert.That(_a.HoldsFresh(again), Is.True, "the same browser on a new link");
        Assert.That(_a.Refuse(_cab, again), Is.True);
        Assert.That(_a.HoldsFresh(again), Is.False);
        _a.Introduce(again, PhoneKey, "Phone");
        Assert.That(_a.HoldsFresh(again), Is.False, "taken back: it must ask");
        var stranger = Guid.NewGuid();
        _a.Introduce(stranger, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Phone");
        Assert.That(_a.HoldsFresh(stranger), Is.False);
    }

    [Test]
    public async Task A_phone_in_a_pocket_stops_nothing_but_what_it_moved_by_hand()
    {
        LetPhoneIn();
        async Task CabOnly() { for (int i = 0; i < 9; i++) { await Task.Delay(200); _a.Refresh(_cab); _a.SweepStale(); } }
        await CabOnly();
        Assert.That(_a.HoldsFresh(_phone), Is.False, "a silent phone's commands do nothing");
        Assert.That(_revoked, Is.Empty);
        Assert.That(_handsOff, Is.Empty);
        Assert.That(_a.IsHolder(_cab), Is.True);

        _a.Refresh(_phone);
        Assert.That(_a.HoldsFresh(_phone), Is.True, "taken out of the pocket");
        _a.HandsOn(_phone);
        await CabOnly();
        Assert.That(_handsOff, Has.Count.EqualTo(1), "Free Drive from the phone ends, once");
        Assert.That(_revoked, Is.Empty);
    }

    [Test]
    public void The_cabs_screen_gone_is_the_failsafe_even_with_a_phone_there()
    {
        LetPhoneIn();
        _a.Drop(_cab);
        Assert.That(_revoked, Has.Count.EqualTo(1));
        Assert.That(_a.HoldsFresh(_phone), Is.False, "nobody operates without a seat taken");
        Assert.That(_a.Acquire(_phone, "Browser"), Is.True);
        Assert.That(_a.HoldsFresh(_phone), Is.True);

        // The cab's screen is back: its seat too, with no failsafe on the way; the phone keeps full access.
        var cab = Guid.NewGuid();
        _a.Introduce(cab, CabKey, "Tablet");
        Assert.That(_a.IsHolder(cab), Is.True);
        Assert.That(_a.HoldsFresh(_phone), Is.True);
        Assert.That(_revoked, Has.Count.EqualTo(1));
    }

    [Test]
    public void An_observer_that_took_the_empty_seat_keeps_it_and_the_cab_operates_beside_it()
    {
        _a.Drop(_cab);
        _a.Acquire(_phone, "Browser");
        var cab = Guid.NewGuid();
        _a.Introduce(cab, CabKey, "Tablet");
        Assert.That(_a.IsHolder(_phone), Is.True);
        Assert.That(_a.HoldsFresh(cab), Is.True, "not locked out");
    }

    [Test]
    public void The_cab_gets_the_seat_back_from_a_page_nobody_sees_and_a_phone_does_not_get_it()
    {
        LetPhoneIn();
        _a.Drop(_cab);
        var tab = Guid.NewGuid();
        _a.Acquire(tab, "Browser");
        var phone = Guid.NewGuid();
        _a.Introduce(phone, PhoneKey, "Phone", holderHidden: true);
        Assert.That(_a.IsHolder(tab) && _a.HoldsFresh(phone), Is.True, "a phone goes into a pocket: never the seat by itself");
        var cab = Guid.NewGuid();
        _a.Introduce(cab, CabKey, "Tablet", holderHidden: true);
        Assert.That(_a.IsHolder(cab), Is.True);
        Assert.That(_a.HoldsFresh(tab), Is.False);
    }

    [Test]
    public void A_screen_that_steps_back_only_watches()
    {
        LetPhoneIn();
        _a.HandsOn(_phone);
        Assert.That(_a.StepBack(_phone, "it only watches now"), Is.True);
        Assert.That(_a.HoldsFresh(_phone), Is.False);
        Assert.That(_handsOff, Has.Count.EqualTo(1));
        Assert.That(_a.StepBack(_cab, "x"), Is.False, "the seat is not given up this way");
    }

    [Test]
    public void The_frame_says_who_has_full_access_and_who_asks()
    {
        LetPhoneIn();
        var other = Guid.NewGuid();
        _a.Ask(other, "Tab\nlet" + new string('x', 100));
        using var r = new System.IO.BinaryReader(new System.IO.MemoryStream(WireCodec.EncodeControlState(_a.Snapshot())));
        string Str() { int n = r.ReadInt32(); return System.Text.Encoding.UTF8.GetString(r.ReadBytes(n)); }
        r.ReadByte();
        Assert.That(r.ReadByte(), Is.EqualTo(1));
        Assert.That(Str(), Is.EqualTo(_cab.ToString()));
        Str();
        Assert.That(r.ReadByte(), Is.EqualTo(1));
        Assert.That((Str(), Str()), Is.EqualTo((_phone.ToString(), "Phone")));
        Assert.That(r.ReadByte(), Is.EqualTo(1));
        Assert.That(Str(), Is.EqualTo(other.ToString()));
        Assert.That(Str(), Has.Length.EqualTo(40).And.StartsWith("Tablet"), "a name is short and on one line");
        Assert.That(r.BaseStream.Position, Is.EqualTo(r.BaseStream.Length));
    }
}
