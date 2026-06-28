# Contributing to WinIB

Thanks for taking a look. WinIB is a one-person, best-effort project, and the
most useful contributions are often not code — they're **real-world reports**.

## The most valuable thing you can do

I only have **Dell** hardware on hand. The two areas I genuinely can't validate
myself are:

1. **HP and Lenovo pack extraction** — the catalogs load and parse, but the
   self-extracting `.exe` step is untested on real metal.
2. **Non-Dell RAID / Intel VMD machines** — the boot-image driver injection is
   validated on Dell only.

If you run a build on HP, Lenovo, or a non-Dell RAID/VMD machine, please
[open an issue](https://github.com/jayrbarrios/WinIB/issues) with:

- Vendor / model and the Windows build you targeted
- Whether it succeeded or failed
- The relevant slice of the **build log** (the Log page has **Export log…**) —
  especially the `running: …` / `Extracted (N INF files)` lines

That single data point helps more than almost anything else.

## Bug reports

Open an issue with what you did, what you expected, what happened, and the
exported build log. Screenshots of the Log page are great too.

## Pull requests

PRs are welcome. A few notes on the project so a change fits cleanly:

- It's a single **WPF** project on **.NET 10** with **no NuGet dependencies** —
  please keep it dependency-free unless there's a strong reason.
- Keep the existing code style (the engine lives under `Engine/`, views under
  `Views/`).
- Build with `dotnet build WinIB.sln -c Release` or Visual Studio 2022.
- For anything large, open an issue first so we can talk through the approach.

## Scope

WinIB is deliberately focused on **driver-injected deployment images for lab and
demo use**. Features that drift far from that (general MDT/SCCM replacement,
cloud orchestration, etc.) are probably out of scope — but feel free to ask.

## Licensing

By contributing, you agree your contributions are licensed under the
[MIT License](LICENSE) that covers the project.
