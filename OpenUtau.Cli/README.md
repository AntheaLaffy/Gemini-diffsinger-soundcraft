# OpenUtau CLI (`openutau-cli`)

`openutau-cli` is a cross-platform, headless command-line interface for OpenUtau covering project creation and editing, format conversion, offline audio rendering (mixdown and stems), voicebanks, phonemizers, G2P dictionaries, `.oudep` dependency packages, audio analysis, and configuration management.

## Building & Running

```bash
# Build
dotnet build OpenUtau.Cli/OpenUtau.Cli.csproj -c Release

# Run directly from source
dotnet run --project OpenUtau.Cli/OpenUtau.Cli.csproj -- --help

# Publish self-contained binary (example: Linux x64)
dotnet publish OpenUtau.Cli/OpenUtau.Cli.csproj -c Release -r linux-x64 --self-contained true
```

## Global Options

Global options may be placed anywhere on the command line:

- `-h, --help` — Show help for the current command
- `-V, --version` — Print CLI and `OpenUtau.Core` version
- `--json` — Emit machine-readable JSON on `stdout` (diagnostic output suppressed on `stderr`)
- `-q, --quiet` — Suppress informational `stderr` messages
- `-v, --verbose` — Enable verbose diagnostic logging on `stderr`
- `--no-color` — Disable ANSI color output
- `--data-dir <dir>` — Override OpenUtau data directory (isolated from `~/.local/share/OpenUtau`)
- `--cache-dir <dir>` — Override OpenUtau cache directory
- `--singer-dir <dir>` — Add extra singer search directory (repeatable)

## Exit Codes

- `0` — Success
- `1` — Runtime / validation / I/O error
- `2` — CLI usage / argument / option error
- `130` — Cancelled (`Ctrl+C`)

## Command Groups

### Project & Rendering
- `project` — `new`, `info`, `validate`, `tempo`, `timesig`, `key`, `import-tracks`, `expressions` (`--add`, `--remove`, `--sync-suggested`), `save-template`
- `convert` — Convert between `.ustx`, `.ust`, `.mid`, `.vsqx`, `.svp`, `.ufdata`, `.musicxml`, `.vvproj`, and `.ds`; `convert detect <file>`
- `render` — Render stereo mixdown WAV or `--stems` per-track mono WAVs, with `--track`, `--start-tick`/`--end-tick`, `--start-bar`/`--end-bar`, `--no-mixfx`, `--renderer`, `--singer`, `--pref <Key=Value>`, `--dry-run`

### Editing
- `track` — `list`, `add`, `remove`, `set` (singer, phonemizer, renderer, volume, pan, mute, solo, MixFX), `move`, `expressions`
- `part` — `list`, `add-voice`, `add-wave`, `remove`, `set`, `merge`, `split`
- `note` — `list`, `add` (single or `--from-json`), `edit`, `remove`, `lyrics`, `commonnote`, `curves`, `masked-curves`
- `batch` — `list`, `run` (all 33 built-in + external `BatchEdit`s), `legacy-list`, `legacy-run`

### Assets & Tools
- `singer` — `list`, `info`, `otos`, `check`, `install` (archives & `.vogeon`), `publish`, `regen-frq` (`dio|harvest|pyin|crepe`), `merge`
- `phonemizer` — `list`, `test`, `g2p` (all 14 embedded G2P packs), `install`, `init-js`
- `package` — `list`, `search`, `install`, `uninstall`, `check`
- `tool` — `list` (renderers, resamplers, wavtools), `inspect` (engine capabilities, suggested expressions, manifest, packages), `install`

### Analysis & Maintenance
- `analyze` — `info`, `slice`, `f0` (`dio|harvest|pyin|crepe|rmvpe`), `hnsep`, `transcribe` (`some|game`), `pitch-to-part`
- `config` — `paths`, `get`, `set`, `reset`
- `cache` — `info`, `clear`
- `completion` — `bash`, `zsh`, `fish`, `powershell`

## Examples

```bash
# Create a project, add a voice part and notes, then render with a specific singer folder
openutau-cli project new -o song.ustx --bpm 130
openutau-cli track set song.ustx 0 --singer "ja_cv" --phonemizer "JA CV" -i
openutau-cli part add-voice song.ustx --name "Verse" --duration 3840 -i
openutau-cli note add song.ustx --pos 0 --dur 480 --tone C4 --lyric "あ" -i
openutau-cli render song.ustx -o mix.wav

# Export DiffSinger script or MIDI
openutau-cli convert song.ustx -o song.mid
openutau-cli convert song.ustx --to ds -o verse.ds

# Inspect engine parameters, sync suggested expressions, and override engine prefs per render
openutau-cli tool inspect DIFFSINGER --singer MyDiffSinger --json
openutau-cli project expressions song.ustx --sync-suggested -i
openutau-cli render song.ustx -o mix.wav --pref DiffSingerStepsVariance=10 --pref WorldlineR=1

# Shell completion (bash)
source <(openutau-cli completion bash)
```
