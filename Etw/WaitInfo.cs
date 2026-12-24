namespace ThreadScope;

internal static class WaitInfo
{
    private static readonly string[] Names =
    {
        "Executive", "FreePage", "PageIn", "PoolAllocation", "DelayExecution", "Suspended", "UserRequest", "WrExecutive",
        "WrFreePage", "WrPageIn", "WrPoolAllocation", "WrDelayExecution", "WrSuspended", "WrUserRequest", "WrEventPair", "WrQueue",
        "WrLpcReceive", "WrLpcReply", "WrVirtualMemory", "WrPageOut", "WrRendezvous", "WrKeyedEvent", "WrTerminated", "WrProcessInSwap",
        "WrCpuRateControl", "WrCalloutStack", "WrKernel", "WrResource", "WrPushLock", "WrMutex", "WrQuantumEnd", "WrDispatchInt",
        "WrPreempted", "WrYieldExecution", "WrFastMutex", "WrGuardedMutex", "WrRundown", "WrAlertByThreadId", "WrDeferredPreempt",
    };

    public static string Name(int r) => r >= 0 && r < Names.Length ? Names[r] : "Reason " + r;

    public static string Hint(int r, int mode)
    {
        switch (r)
        {
            case 0 or 7: return mode == 0 ? "waiting inside a driver or the kernel (GPU fence, driver event...)" : "waiting for a kernel object";
            case 6 or 13: return "WaitForSingleObject / WaitForMultipleObjects on an event, semaphore or other handle";
            case 4 or 11: return "Sleep() or a timer delay";
            case 15: return "waiting for work in a queue (thread pool, IO completion port)";
            case 16 or 17: return "waiting for another process (ALPC / RPC / COM call)";
            case 37: return "SRW lock, condition variable or WaitOnAddress (usually the game's own job system)";
            case 33: return "Sleep(0) / SwitchToThread (gave the core away on purpose)";
            case 2 or 9: return "waiting for memory to be read back from disk (page fault)";
            case 1 or 8: return "no free memory pages";
            case 5 or 12: return "thread is suspended";
            case 21: return "critical section / keyed event contention";
            case 27 or 28 or 29 or 34 or 35: return "kernel lock contention";
            case 30: return "ran out its time slice";
            case 32 or 38: return "preempted by a higher priority thread";
            case 14: return "event pair (client/server pairing)";
            case 18 or 19: return "virtual memory / page-out operation";
            case 31: return "waiting on an interrupt-level dispatcher object";
            default: return "";
        }
    }
}
