# Actynote.Bench

Runs the real extraction pipeline (`ExtractionPipeline`: window planning, extraction, validation, quote resolution,
pass 1 dedupe, pass 2 consolidation) over the documents in `samples/` for every **model × window profile × detail**
combination, with no database, queue or UI. Use it to compare models and extraction detail levels on identical input,
and to spot regressions after changing prompts or pipeline code.

## Use

```bash
cp tools/Actynote.Bench/bench.sample.json tools/Actynote.Bench/bench.json   # gitignored; edit models/settings
dotnet run --project tools/Actynote.Bench -- --config tools/Actynote.Bench/bench.json --docs 01 --models llama3.1-8b,qwen3.5-9b --profiles 16k-low
```

The sample config runs `llama3.1:8b` and `qwen3.5:9b` at the same 16k context profile with merging set to Low,
then compares Brief, Balanced and Detailed on sample `01`. Change the context value to match the actual Ollama
model settings before comparing with app runs. Add more document prefixes or profiles for broader comparisons.

## Apple on-device models

On a Mac running macOS 26 or later with Apple Intelligence available, use the native Apple Foundation Models
framework through the included Swift bridge. The first run builds that bridge with the installed Xcode toolchain.
The model runs locally on the Mac; no endpoint or API key is used. The bridge reads the current system model’s
context size at startup. Select a profile at or below that size; the included 4k profile is a conservative option:

```bash
dotnet run --project tools/Actynote.Bench -- --config tools/Actynote.Bench/bench.json \\
  --docs 01 --models apple-foundation-model --profiles apple-4k-low
```

The profile cap applies to the whole prompt. A sample longer than the available room is split by the existing
window planner. The Apple framework chooses its on-device model; `model` is a report label rather than a downloadable
model identifier. Model availability depends on the Mac, Apple Intelligence settings, and the system model download.

A profile can set `"mergeLevel": "Low" | "Medium" | "Aggressive"` (default Medium). Older configs without a `details`
array continue to run Balanced only. Add `"details": ["Brief", "Balanced", "Detailed"]` to compare all levels.

Handy options: `--docs 01,04` (name prefixes), `--models`, `--profiles`, `--details Brief,Balanced,Detailed`,
`--max-docs 2` (first 2 documents only; smoke test), `--runs 3` (repeats, shows spread),
`--baseline bench-results/bench-<earlier>.json` (note-count deltas). `--help` lists all.

For hosted providers put the key in an environment variable and name it with `apiKeyEnv`; don't put keys in `bench.json`.
Ctrl+C stops after the current call and still writes the results.

## Output

A table on the console, plus `bench-results/bench-<timestamp>.json` (per-run detail level, metrics, every note and warning) and a `.csv`.
Per run: notes, windows and failed windows, notes found before/after each merge pass, whether pass 2 ran or was skipped
(candidate list over budget), evidence quality (exact / normalised / **whole-segment fallback**), notes with owner and due,
tokens, and seconds.

## Limits

- No ground truth yet: it measures volume and reliability, not whether each note is a *correct* action. Compare the
  saved note lists and warnings, not just counts; a higher count is not automatically better. Next step is `*.expected.json`
  files per sample and precision/recall scoring.
- Flag counts and merging in the database layer (`ActionItemLink`, `NoteGraph`) aren't exercised.
- Ollama only honours the context window you configured server-side (`num_ctx`); the profile sets how the app windows the
  document, not what the server allows.
- Apple Foundation Models report no token usage through this bridge, so token columns remain empty for Apple runs.
