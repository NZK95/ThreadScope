<div align="center">

<img src="https://readme-typing-svg.demolab.com?font=JetBrains+Mono&weight=700&size=36&color=8B8B8B&center=true&vCenter=true&width=400&height=60&repeat=false&lines=ThreadScope" alt="ThreadScope"/>

![GitHub Last Commit](https://img.shields.io/github/last-commit/NZK95/ThreadScope?style=flat-square&color=2b2b2b)
[![Downloads](https://img.shields.io/github/downloads/NZK95/ThreadScope/total?style=flat-square&color=3a3a3a)](https://github.com/NZK95/ThreadScope/releases)
![GitHub Stars](https://img.shields.io/github/stars/NZK95/ThreadScope?style=flat-square&color=2f2f2f)
![GitHub Issues](https://img.shields.io/github/issues/NZK95/ThreadScope?style=flat-square&color=252525)
![Platform](https://img.shields.io/badge/platform-Windows-2a2a2a?style=flat-square&logo=windows&logoColor=lightgrey)

<img src="docs/images/4.png" width="800"/>

</div>

## Disclaimer
> [!WARNING]
> Changing priorities and affinity can cause stutters, freezes or crashes. ThreadScope does not promise more FPS.
>
> Games with anti-cheat may block these changes or not allow them at all. Check the rules of your game first. You use this program at your own risk.

## Introduction
Task Manager shows how busy your CPU is, but not **why** a game stutters. **ThreadScope** looks at every thread: which core it runs on, who kicks it off that core, how long it waits and which drivers interrupt it. You can then change priority or affinity and check whether it actually helped.

## Features
- Process tree with priority, affinity, memory, I/O and GPU priority
- Live thread list: cycles, context switches, wait reasons, guessed thread roles
- Per-core load, frequency, ISR/DPC and top threads
- Absolute priority 16-31 without a real-time process class 
- Inspector with a timeline and a full report for one thread
- Before / after comparison of two recordings
- Wake graph, starred and renamed threads
- Dark, AMOLED and light themes

## Download
Get the latest version from [Releases](https://github.com/NZK95/ThreadScope/releases).

## Requirements
- Windows x64
- Administrator privileges

## How to use it with a game
The rule is simple: **measure, change one thing, measure again.**

1. Start ThreadScope and the game. In the game, go to a place you can repeat: the same map, spot or replay.
2. On **Processes**, double-click the game to open its threads. Star the important ones with `Space` (usually the main and render threads, the ones using the most cycles).
3. On **ETW**, leave **Interrupts (ISR/DPC)** and **Extended data** checked, type a label such as `before`, and record while you play.
4. Find the problem (see the table below).
5. Change **one** thing. Double-click a thread to set its priority, cores or ideal core.
6. Record again in the same place with the label `after`.
7. Press **Compare...**. Check **All threads (overview)** first, then the main thread. Changes marked as noise mean nothing happened.
8. For more advanced analysis go to **Inspector**.

## What to look for

| What you see | What to try |
|---|---|
| The main thread often waits for a core | Look at **Preempted by** in the Inspector to find who takes its core |
| A browser, launcher or recorder keeps interrupting the game | Close it, or lower its priority |
| One core has a lot of ISR/DPC time and a game thread runs there | Move that thread to other cores |
| Two heavy threads share one physical core (SMT sibling) | Give them ideal cores on different physical cores |
| The thread jumps between cores all the time | Try an ideal core before a hard affinity |

## Function names
Function names need `dbghelp.dll` and `symsrv.dll` from **Debugging Tools for Windows** (part of the Windows SDK). If ThreadScope cannot find them, it shows a bar where you can choose the file.

## How roles are detected
**First pass, live.** ThreadScope checks these in order and takes the first match:
 
1. Words in the thread name (`render`, `audio`, `input`, `net`...)
2. The module the thread started in (GPU driver, audio, network, anti-cheat or overlay)
3. Four or more threads with the same start address: **Worker**
4. The oldest thread of the process: **Main**
5. Almost no CPU time: **Idle**
 
**Second pass, after an ETW recording.** Roles are refined by what threads actually do: how busy they are, who wakes them and whom they wake. The busiest thread becomes **Main/UI**, a thread that exchanges frames with `dwm.exe` becomes **Present**, and there are roles for job workers and for threads woken by GPU, network, audio or disk interrupts.
 
The thread details panel shows why a role was chosen.

## Need to know
> [!CAUTION]
> - Some game threads cannot be changed because of access rights, even when ThreadScope runs as administrator. Anti-cheat protection is a common reason.
>
> - Some threads show no name or start address. ThreadScope gives them a **role** so you can still tell them apart.
>
> - Roles are a guess and can be wrong. Treat them as a hint.
>
> - **Always measure performance before and after.** It is easy to break the thread hierarchy the game developer designed, and end up worse than before.
>
> - Changes do not survive a game restart, and thread IDs are new on every launch.
>
> - Drivers from other vendors (for example NVIDIA) have no public symbols, so their functions show as module + offset.
>
> - The bottom panel generates rules for ThreadTuner, a separate tool. You can hide it in Settings.
>

## Troubleshooting
Found a bug? Report it in the [issue tracker](https://github.com/NZK95/ThreadScope/issues).

ETW recording uses the single NT Kernel Logger, so close System Informer or WPA if they are recording.
