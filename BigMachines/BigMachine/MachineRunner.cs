// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;

namespace BigMachines;

/// <summary>
/// Collects the machines that need attention while their control is locked, and processes them after the lock is released.
/// </summary>
internal class MachineRunner
{
    private readonly List<Machine> list = new(); // Expired or due machines
    private readonly List<Machine> lifespanList = new(); // Expired machines that the timer must not run
    private DateTime utcNow;
    private TimeSpan elapsed;

    public void Prepare(DateTime utcNow, TimeSpan elapsed)
    {
        this.utcNow = utcNow;
        this.elapsed = elapsed;
    }

    public void Add(Machine machine)
    {
        if (machine.AdvanceTimers(this.utcNow, this.elapsed))
        {
            this.list.Add(machine);
        }
    }

    public void AddLifespan(Machine machine)
    {
        if (machine.AdvanceLifespan(this.utcNow, this.elapsed))
        {
            this.lifespanList.Add(machine);
        }
    }

    public void RunAndClear()
    {
        foreach (var x in this.list)
        {
            x.Process(this.utcNow);
        }

        foreach (var x in this.lifespanList)
        {
            x.TryTerminate(this.utcNow);
        }

        this.list.Clear();
        this.lifespanList.Clear();
    }
}
