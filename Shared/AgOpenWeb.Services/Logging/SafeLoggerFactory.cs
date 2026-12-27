// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.Logging;

/// <summary>
/// The program's logging, which never throws at the one who logs. The library writes a line to every log and
/// then throws what one of them threw (the Windows event log refusing it, a full disk): at the GPS cycle, whose
/// position was lost with it, and at the host loop reporting that, which ended the program. The logs that work
/// still get the line; the first failure is told on the error output.
/// </summary>
public sealed class SafeLoggerFactory(ILoggerFactory inner) : ILoggerFactory
{
    private int _told;

    public ILogger CreateLogger(string categoryName) => new SafeLogger(this, inner.CreateLogger(categoryName));

    public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);

    public void Dispose() => inner.Dispose();

    private void Failed(Exception ex)
    {
        if (System.Threading.Interlocked.Exchange(ref _told, 1) != 0) return;
        try { Console.Error.WriteLine($"[log] a log cannot be written, going on without it: {(ex.InnerException ?? ex).Message}"); }
        catch { /* no error output either: nowhere left to tell it */ }
    }

    private sealed class SafeLogger(SafeLoggerFactory owner, ILogger log) : ILogger
    {
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            try { log.Log(logLevel, eventId, state, exception, formatter); }
            catch (Exception ex) { owner.Failed(ex); }
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            try { return log.IsEnabled(logLevel); }
            catch (Exception ex) { owner.Failed(ex); return true; }   // (one log failed to answer: the line is still offered to the others)
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            try { return log.BeginScope(state); }
            catch (Exception ex) { owner.Failed(ex); return null; }
        }
    }
}
