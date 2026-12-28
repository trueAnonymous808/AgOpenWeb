// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using static AgOpenWeb.VirtualTerminal.Tests.TerminalWithImplement;

namespace AgOpenWeb.VirtualTerminal.Tests;

/// <summary>What an implement hears of the operator's keys, with the terminal's real library.</summary>
[NonParallelizable] // the library allows one terminal stack in a process
public class TerminalKeysTests
{
    private const int LetGo = 0, Pressed = 1, Held = 2, Aborted = 3;
    private TerminalWithImplement _t = null!;

    [SetUp] public void SetUp() => _t = new TerminalWithImplement(1f);
    [TearDown] public void TearDown() => _t.Dispose();

    private int[] States(ushort id) => _t.Heard.Where(h => h.Id == id).Select(h => h.State).ToArray();

    private void Hears(ushort id, int state) => Until(() => States(id).Contains(state), $"the implement hears {state} of {id}");

    [Test]
    public void A_key_is_pressed_held_every_200_ms_and_let_go()
    {
        _t.Keys.Press(0, false, Raise);
        Thread.Sleep(1100);
        _t.Keys.Release(0, false, Raise, aborted: false);
        Hears(Raise, LetGo);
        var states = States(Raise);
        Assert.That(states[0], Is.EqualTo(Pressed));
        Assert.That(states[^1], Is.EqualTo(LetGo));
        Assert.That(states[1..^1], Is.All.EqualTo(Held));
        // Each held was sent twice before: by the library and by the program.
        Assert.That(states.Length - 2, Is.InRange(2, 6), "held in 1.1 s");
        Assert.That(_t.Heard[0], Is.EqualTo(new KeyHeard(false, Pressed, Raise, Work, 1)));
    }

    [TestCase(false, Raise)]
    [TestCase(true, Button)]
    public void A_key_held_when_an_alarm_comes_up_is_ended_and_not_repeated(bool button, ushort id)
    {
        _t.Keys.Press(0, button, id);
        Hears(id, Held);
        _t.Show(AlarmWithKey);
        Hears(id, Aborted);
        Thread.Sleep(500);
        Assert.That(States(id)[^1], Is.EqualTo(Aborted), "nothing after its end");
        _t.Keys.Release(0, button, id, aborted: false);
        Thread.Sleep(100);
        Assert.That(States(id).Count(s => s is Aborted or LetGo), Is.EqualTo(1), "one end, though the finger is lifted later");
    }

    [Test]
    public void A_key_that_has_left_the_screen_is_not_pressed()
    {
        _t.Show(Other);
        _t.Keys.Press(0, false, Raise);
        Thread.Sleep(300);
        Assert.That(States(Raise), Is.Empty);
    }

    [Test]
    public void A_key_let_go_just_before_the_link_broke_is_ended_again_when_it_is_back()
    {
        _t.Keys.Press(0, false, Raise);
        _t.Keys.Release(0, false, Raise, aborted: false);
        _t.Now = 5000;
        _t.Keys.Press(0, false, Lower);
        _t.Keys.Release(0, false, Lower, aborted: false);
        Hears(Lower, LetGo);
        _t.Forget();
        _t.Now = 5900; // the link is found broken after a second of silence
        _t.Keys.OnLinkDown();
        _t.Keys.OnLinkUp();
        Hears(Lower, Aborted);
        Thread.Sleep(100);
        Assert.That(_t.Heard.Select(h => (h.Id, h.State)), Is.EqualTo(new[] { (Lower, Aborted) }), "the one let go long before is not");
        _t.Keys.OnLinkDown();
        _t.Keys.OnLinkUp();
        Thread.Sleep(100);
        Assert.That(_t.Heard, Has.Count.EqualTo(1), "once");
    }

    [Test]
    public void Every_key_still_down_is_ended_before_another_implement_is_shown_or_control_goes()
    {
        _t.Keys.Press(0, false, Raise);
        _t.Keys.Press(0, true, Button);
        _t.Keys.AbortAll(0);
        Hears(Raise, Aborted);
        Hears(Button, Aborted);
        Thread.Sleep(400);
        Assert.That(_t.Heard.TakeLast(2).Select(h => h.State), Is.All.EqualTo(Aborted));
    }

    [Test]
    public void An_alarm_without_a_key_is_acknowledged_with_the_terminals_own()
    {
        _t.Keys.Acknowledge(0);
        Thread.Sleep(300);
        Assert.That(_t.Heard, Is.Empty, "no alarm is shown");
        _t.Show(AlarmWithoutKey);
        _t.Keys.Acknowledge(0);
        Until(() => _t.Heard.Count >= 2, "the acknowledgement is pressed and let go");
        Assert.That(_t.Heard, Is.EqualTo(new[]
        {
            new KeyHeard(false, Pressed, 0xFFFF, AlarmWithoutKey, 0), new KeyHeard(false, LetGo, 0xFFFF, AlarmWithoutKey, 0),
        }));
    }
}
