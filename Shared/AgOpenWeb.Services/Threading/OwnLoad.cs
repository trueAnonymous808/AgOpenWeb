// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.Threading;

/// <summary>
/// Whether the program may go before the others (<see cref="GuidanceFirst"/>), from the processor time it takes itself.
/// It may while it takes little. When it leaves the others less than one processor for half a second (a loop that never
/// ends, a very large field in work on a small computer), its own page beside it gets too little to answer, and a page
/// that is silent for 1.5 s switches AutoSteer off. Then it goes with the others, until it has been calm for a while:
/// 10 s, and twice as long each time it happens again. Measured with a loop of the program's own on every processor of two:
/// always first, the page was silent for up to 2.3 s, lost its hold three times in 15 s, and the modules got 66 steering
/// packets a second; stepping aside 0.65 s, not once, and 72.
/// </summary>
public sealed class OwnLoad(int processors)
{
    /// <summary>How often <see cref="Step"/> is to be called.</summary>
    public const double LookSeconds = 0.25;
    private const double ShortestCalm = 10, LongestCalm = 320, Forgotten = 600;

    private readonly double _tooMuch = Math.Max(0.5, processors - 1);
    private double _wait = ShortestCalm, _calm, _ahead;
    private bool _wasTooMuch;

    /// <summary>The program may go before the others.</summary>
    public bool Ahead { get; private set; } = true;

    /// <summary>One look: in the last <paramref name="seconds"/> the program took <paramref name="processorSeconds"/> on all
    /// processors together. Returns <see cref="Ahead"/>.</summary>
    public bool Step(double seconds, double processorSeconds)
    {
        if (seconds <= 0) return Ahead;
        double taken = processorSeconds / seconds;
        bool tooMuch = taken > _tooMuch;
        if (Ahead)
        {
            _ahead += seconds;
            if (_ahead > Forgotten) _wait = ShortestCalm;
            if (tooMuch && _wasTooMuch) (Ahead, _calm) = (false, 0);
        }
        else
        {
            _calm = taken > _tooMuch / 2 ? 0 : _calm + seconds;   // (half: with the others beside it, it gets less than it wants)
            if (_calm >= _wait) (Ahead, _ahead, _wait) = (true, 0, Math.Min(_wait * 2, LongestCalm));
        }
        _wasTooMuch = tooMuch;
        return Ahead;
    }
}
