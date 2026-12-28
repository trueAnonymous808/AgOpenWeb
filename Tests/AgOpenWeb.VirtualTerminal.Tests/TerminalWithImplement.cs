// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.Json;
using SharpIsoTerm;
using SharpIsoTerm.Interop;

namespace AgOpenWeb.VirtualTerminal.Tests;

/// <summary>
/// The library's terminal and an implement of its own self-test on a bus within this process, with a made-up
/// pool: a page with number fields, two soft keys and a button, a page without them, an alarm with a key and
/// one without. <see cref="Heard"/> is what the implement hears of the keys.
/// </summary>
internal sealed class TerminalWithImplement : IDisposable
{
    public const ushort Work = 1000, Other = 1001, AlarmWithKey = 2000, AlarmWithoutKey = 2001;
    public const ushort Raise = 5000, Lower = 5001, Answer = 5002, Button = 6000, FirstNumber = 9000;

    /// <summary>A key as the implement hears it: 0 let go, 1 pressed, 2 held, 3 aborted.</summary>
    public readonly record struct KeyHeard(bool Button, int State, ushort Id, ushort Mask, int Code);

    private readonly List<KeyHeard> _heard = [];
    private readonly List<string> _messages = [];
    public VirtualTerminalStack Stack { get; }
    public TerminalKeys Keys { get; }
    public ImplementFirst First { get; }
    public long Now;
    public ulong? Shown { get; private set; }
    public IReadOnlyList<WorkingSetInfo> Connected { get; private set; } = [];

    public SharpIsoTerm.VirtualTerminal Terminal => Stack.Terminals[0];
    public List<KeyHeard> Heard { get { lock (_heard) return [.. _heard]; } }
    public void Forget() { lock (_heard) _heard.Clear(); }

    public TerminalWithImplement(params float[] scales) : this(1, -1, scales) { }

    /// <summary><paramref name="implements"/> of them, the one that claims its address as number
    /// <paramref name="controller"/> being a task controller to the terminal (-1: none).</summary>
    public TerminalWithImplement(int implements, int controller, params float[] scales)
    {
        List<uint> claimed = [];
        uint second = uint.MaxValue;
        FrameSender send = (channel, id, data, extended) =>
        {
            if (channel == 0 && (id >> 16 & 0xFF) == 0xE6 && data.Length == 8 && data[0] <= 1)
                lock (_heard)
                    _heard.Add(new KeyHeard(data[0] == 1, data[1], (ushort)(data[2] | data[3] << 8), (ushort)(data[4] | data[5] << 8), data[6]));
            uint format = id >> 16 & 0xFF, to = id >> 8 & 0xFF, from = id & 0xFF;
            if (channel == 1)
            {
                if (implements > 1 && format < 240 && to == Twin) { second = from; id -= 0x100; }
                if (format == 0xEE && data.Length == 8)
                    lock (claimed)
                    {
                        if (!claimed.Contains(from)) claimed.Add(from);
                        if (claimed.IndexOf(from) == controller) { var told = data.ToArray(); told[5] = 130; data = told; }
                    }
                Receive(0, id, data, extended);
                return;
            }
            // The library tells only the first of two implements in one process of a terminal. The second one sees a terminal of
            // its own at the next address, which is the same one.
            bool all = format >= 240 || to == 0xFF, twin = implements > 1 && from == Twin - 1;
            if (!twin || all || to != second) Receive(1, id, data, extended);
            if (!twin || !all && to != second) return;
            var its = data.ToArray();
            if (format == 0xEE) its[0] ^= 0x40;   // (an address claim: another serial number)
            Receive(1, id + 1, its, extended);
        };
        Stack = new VirtualTerminalStack(new VirtualTerminalOptions { Send = send, Store = new MemoryPoolStore(), PhysicalKeys = 12 });
        Terminal.Message += json => { lock (_messages) _messages.Add(json); };
        Terminal.WorkingSetsChanged += (shown, list) => { Shown = shown; Connected = list; };
        Keys = new TerminalKeys(Stack, send, _ => { }, () => Now);
        First = new ImplementFirst(Stack, (t, name) => Stack.Terminals[t].ActivateAsync(name));
        Stack.Start();
        byte[] pool = Pool(scales);
        for (int i = 0; i < implements; i++)
            On(() => { unsafe { fixed (byte* p = pool) return IsoShim.isoshim_test_implement(0, p, pool.Length); } });
        Until(() => Screen(Work), "the implement's first page is shown");
    }

    private const uint Twin = 0x27;   // the address after the terminal's own

    private static void Receive(int channel, uint id, ReadOnlySpan<byte> data, bool extended)
    {
        unsafe { fixed (byte* p = data) IsoShim.isoshim_receive(channel, id, p, data.Length, extended ? 1 : 0); }
    }

    public int On(Func<int> call) => Stack.InvokeAsync(call).GetAwaiter().GetResult();

    /// <summary>The implement shows another of its pages.</summary>
    public void Show(ushort mask)
    {
        On(() => IsoShim.isoshim_test_show(0, mask));
        Until(() => Screen(mask), $"page {mask} is shown");
    }

    private bool Screen(ushort mask) => Last("screen") is { } json && json.Contains($"\"mask\":{mask},\"kind\":", StringComparison.Ordinal);

    private string? Last(string type) { lock (_messages) return _messages.FindLast(m => m.StartsWith($"{{\"type\":\"{type}\"", StringComparison.Ordinal)); }

    /// <summary>The editor of a number field, as the page gets it.</summary>
    public JsonElement Edit(ushort id)
    {
        Assert.That(Terminal.SelectAsync(id, true).GetAwaiter().GetResult(), Is.True);
        Until(() => Last("edit")?.Contains($"\"o\":{id},", StringComparison.Ordinal) == true, $"the editor of {id}");
        return JsonDocument.Parse(Last("edit")!).RootElement;
    }

    public static void Until(Func<bool> done, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.ElapsedMilliseconds > 20000) Assert.Fail("not within 20 s: " + what);
            Thread.Sleep(5);
        }
    }

    public void Dispose() => Stack.Stop();

    // ISO 11783-6's objects, little-endian.
    private static byte[] Pool(float[] scales)
    {
        const ushort none = 0xFFFF, font = 23000, label = 11000;
        var made = new MemoryStream();
        var w = new BinaryWriter(made);
        void Head(ushort id, byte type) { w.Write(id); w.Write(type); }
        void At(ushort id, short x, short y) { w.Write(id); w.Write(x); w.Write(y); }
        void Mask(ushort id, ushort keys, params (ushort Id, short X, short Y)[] items)
        {
            Head(id, 1); w.Write((byte)1); w.Write(keys); w.Write((byte)items.Length); w.Write((byte)0);
            foreach (var i in items) At(i.Id, i.X, i.Y);
        }
        void Alarm(ushort id, ushort keys)
        {
            Head(id, 2); w.Write((byte)1); w.Write(keys); w.Write((byte)0); w.Write((byte)3); w.Write((byte)1); w.Write((byte)0); At(label, 10, 10);
        }
        void SoftKeys(ushort id, params ushort[] keys)
        {
            Head(id, 4); w.Write((byte)1); w.Write((byte)keys.Length); w.Write((byte)0);
            foreach (ushort k in keys) w.Write(k);
        }
        void Key(ushort id, byte code) { Head(id, 5); w.Write((byte)1); w.Write(code); w.Write((byte)0); w.Write((byte)0); }

        Head(0, 0); w.Write((byte)1); w.Write((byte)1); w.Write(Work); w.Write((byte)1); w.Write((byte)0); w.Write((byte)0); At(label, 0, 0);
        Mask(Work, 4000, [(Button, 10, 10), .. scales.Select((_, i) => ((ushort)(FirstNumber + i), (short)10, (short)(60 + 24 * i)))]);
        Mask(Other, none, (label, 10, 10));
        Alarm(AlarmWithKey, 4001);
        Alarm(AlarmWithoutKey, none);
        SoftKeys(4000, Raise, Lower);
        SoftKeys(4001, Answer);
        Key(Raise, 1); Key(Lower, 2); Key(Answer, 3);
        Head(Button, 6); w.Write((ushort)80); w.Write((ushort)40); w.Write((byte)7); w.Write((byte)0); w.Write((byte)9); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0);
        for (int i = 0; i < scales.Length; i++)
        {
            Head((ushort)(FirstNumber + i), 9); w.Write((ushort)120); w.Write((ushort)20); w.Write((byte)1); w.Write(font); w.Write((byte)0); w.Write(none);
            w.Write(1000u); w.Write(0u); w.Write(100000u); w.Write(0); w.Write(scales[i]); w.Write((byte)4); w.Write((byte)0); w.Write((byte)0); w.Write((byte)1); w.Write((byte)0);
        }
        Head(label, 11); w.Write((ushort)100); w.Write((ushort)20); w.Write((byte)1); w.Write(font); w.Write((byte)0); w.Write(none); w.Write((byte)0);
        w.Write((ushort)4); w.Write("TEST"u8); w.Write((byte)0);
        Head(font, 23); w.Write((byte)0); w.Write((byte)3); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0);
        return made.ToArray();
    }
}
