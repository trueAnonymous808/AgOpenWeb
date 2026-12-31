// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// An exception filter runs before the <c>finally</c> of its <c>try</c>. In the optimised build the compiler gives a value the
/// filter keeps for a moment (an <c>or</c> pattern does) the place of a local of the <c>try</c>, which is out of scope there but
/// still needed by the <c>finally</c>: a <c>lock</c>'s "taken" was set to false, and the lock was never let go. Closing a field
/// then waited for ever once its file had been held by another program (31 December 2026).
/// <code>
/// try { lock (gate) Read(); }
/// catch (Exception ex) when (ex is A or (B and not C)) { }   // wrong: ask a method, when (Refused(ex))
/// </code>
/// This looks at the compiled code of every method of the program. A debug build has a place for each value: nothing to find.
/// </summary>
[TestFixture]
public class FilterKeepsNoLockTests
{
    [Test]
    public void No_exception_filter_writes_over_what_a_finally_still_needs()
    {
        var found = Directory.GetFiles(AppContext.BaseDirectory, "AgOpenWeb.*.dll")
            .Where(f => !f.EndsWith("Tests.dll", StringComparison.Ordinal))
            .SelectMany(f => Assembly.LoadFrom(f).GetTypes()).SelectMany(Overwritten).ToList();
        Assert.That(found, Is.Empty, "let the filter ask a method: when (Refused(ex))");
    }

#if !DEBUG
    [Test]
    public void The_check_finds_one() =>
        Assert.That(Overwritten(typeof(Wrong)), Is.EqualTo(new[] { "AgOpenWeb.ViewModels.Tests.FilterKeepsNoLockTests+Wrong.Read" }));

    private static class Wrong
    {
        private static readonly object Gate = new();

        public static void Read(Action read)
        {
            try { lock (Gate) read(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or (IOException and not FileNotFoundException)) { }
        }
    }
#endif

    private static readonly Dictionary<ushort, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => (ushort)o.Value);

    private static IEnumerable<string> Overwritten(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        foreach (var m in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
        {
            var body = m.GetMethodBody();
            var filters = body?.ExceptionHandlingClauses.Where(c => c.Flags == ExceptionHandlingClauseOptions.Filter).ToList();
            if (filters is not { Count: > 0 }) continue;
            var uses = Locals(body!.GetILAsByteArray()!).ToList();
            foreach (var f in filters)
            {
                var written = uses.Where(u => u.Written && u.At >= f.FilterOffset && u.At < f.HandlerOffset).Select(u => u.Local).ToHashSet();
                var inside = body.ExceptionHandlingClauses.Where(c => c.Flags is ExceptionHandlingClauseOptions.Finally or ExceptionHandlingClauseOptions.Fault
                    && c.TryOffset >= f.TryOffset && c.HandlerOffset + c.HandlerLength <= f.TryOffset + f.TryLength);
                if (inside.Any(c => uses.Any(u => !u.Written && u.At >= c.HandlerOffset && u.At < c.HandlerOffset + c.HandlerLength && written.Contains(u.Local))))
                    yield return type.FullName + "." + m.Name;
            }
        }
    }

    // Every read and write of a local in a method's code.
    private static IEnumerable<(int At, int Local, bool Written)> Locals(byte[] il)
    {
        for (int i = 0; i < il.Length;)
        {
            int at = i;
            ushort code = il[i++];
            if (code == 0xFE) code = (ushort)(0xFE00 | il[i++]);
            var op = Codes[code];
            string name = op.Name!;
            if (name.StartsWith("ldloc", StringComparison.Ordinal) || name.StartsWith("stloc", StringComparison.Ordinal))
                yield return (at, op.OperandType switch
                {
                    OperandType.ShortInlineVar => il[i],
                    OperandType.InlineVar => BitConverter.ToUInt16(il, i),
                    _ => name[^1] - '0',
                }, name[0] == 's');
            i += op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
                _ => 4,
            };
        }
    }
}
