// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// While the heading is protected (no good data) the reverse decision is debounced instead of frozen:
    /// a decision contrary to the current state is accepted only after Count consecutive fixes.
    /// Not held: the decision is followed at once.
    /// </summary>
    public sealed class ReverseDebounce
    {
        public const int Count = 10;
        private int contrary;

        public void Reset() { contrary = 0; }

        /// <summary>A contrary decision is being counted: the state in use may already be wrong for the course.</summary>
        public bool Pending => contrary > 0;

        /// <returns>the reverse state to use for this fix</returns>
        public bool Update(bool held, bool decided, bool current)
        {
            if (!held || decided == current)
            {
                contrary = 0;
                return held ? current : decided;
            }
            if (++contrary >= Count)
            {
                contrary = 0;
                return decided;
            }
            return current;
        }
    }
}
