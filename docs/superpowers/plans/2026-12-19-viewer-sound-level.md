# Viewer Sound Level Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A per-site "Sound level" slider (0–200 %, default 100 %) on the desktop and phone remote-screen viewers, with a soft limiter above 100 % and bit-exact passthrough at 100 %.

**Architecture:** The gain is a pure sample function (`SoundGain`) applied in `ScreenAudio.Read`, after the jitter buffer, so A/V sync never sees it. The level is saved per site next to `ScreenMuted` and flows `Site → ScreenViewerTarget → ScreenViewerViewModel → ScreenAudio`. Desktop and phone share the view model; each gets a slider in its toolbar.

**Tech Stack:** .NET 10, C#, Avalonia 11 + CommunityToolkit.Mvvm, xUnit (+ Avalonia.Headless.XUnit), `Microsoft.Extensions.Time.Testing.FakeTimeProvider`.

**Spec:** `docs/superpowers/specs/2026-12-18-viewer-sound-level-design.md` (approved 2026-12-19, range 0–200 %).

## Global Constraints

- Range **0–200 %**, default **100 %**; linear percent → amplitude (200 % = +6 dB).
- **100 % is bit-for-bit today's sound** (no float round-trip).
- 101–200 %: stateless soft limiter, knee **0.8** of full scale: `y = knee + (1 − knee) · tanh((|x| − knee) / (1 − knee))`, sign kept, clamped to int16.
- Level changes ramp linearly across one `Read` buffer (no clicks).
- No host change, no protocol change: `Version` stays 1; 0.11 / 0.12.0 peers work unchanged.
- 0 % is quiet but is **not** Mute; Mute stays its own button and its own saved value.
- Saved per site as `Site.ScreenVolume` (int, default 100); old `sites.json` without it loads 100.
- Save is debounced **~1 s** and flushed on close.
- AI/MCP helpers get no sound and no level (unchanged).
- Release build 0 warnings; all four test projects green; release version **0.12.1**.

## Review Focus

1. **Out-of-range value in `sites.json`** (hand-edited `"ScreenVolume": 999` or `-5`) → the viewer opens at 200 % / 0 %, never throws, never boosts past 200 %. Test in Task 2.
2. **Closing the viewer inside the debounce window** → the last level is saved exactly once, not lost and not twice. Test in Task 3.
3. **Slider moved while muted** → nothing heard; on Unmute the new level plays; Mute's saved value unchanged. Test in Task 3.
4. **Level set before the host turns sound on** (slider is hidden until `HasSound`, but the saved level comes in with the target) → the first sample played already has the saved level. Test in Task 1 (`ScreenAudio` level set before `OnState`).
5. **Level change while a monitor switch / `Reset` is happening** → `OffsetMs` and `QueuedMs` untouched by any level change. Test in Task 1.

---

### Task 1: Gain + limiter in the sound path

**Files:**
- Create: `src/Ferry.Screen/Viewer/SoundGain.cs`
- Modify: `src/Ferry.Screen/Viewer/ScreenAudio.cs` (`Read`, new `LevelPercent`)
- Test: `tests/Ferry.Screen.Tests/SoundGainTests.cs` (new)

**Interfaces:**
- Produces: `public static class SoundGain { public const int Min = 0, Max = 200, Default = 100; public static int Clamp(int percent); public static void Apply(Span<short> samples, int fromPercent, int toPercent); }`
- Produces: `ScreenAudio.LevelPercent { get; set; }` — clamped via `SoundGain.Clamp`, backed by a `volatile int`, default 100.

- [ ] **Step 1: Write the failing tests** (`SoundGainTests`)
  - `Clamp_keeps_0_to_200`: `Clamp(-5) == 0`, `Clamp(150) == 150`, `Clamp(999) == 200`.
  - `Hundred_is_bit_exact`: random int16 buffer incl. `short.MinValue`/`short.MaxValue`; `Apply(buf, 100, 100)` → identical array.
  - `Fifty_halves`: every `s` → `Math.Round(s * 0.5)` within ±1.
  - `Zero_is_silence`: `Apply(buf, 0, 0)` → all zeros.
  - `Two_hundred_doubles_below_the_knee`: input `|s| ≤ 0.4 · 32767` → exactly `2 · s` (±1).
  - `Two_hundred_full_scale_stays_in_range_and_monotonic`: ramp input −32768…32767 sorted; output within int16, non-decreasing, sign preserved, `out(32767) ≤ 32767` and `> 0.95 · 32767`.
  - `Ramp_has_no_step_at_the_buffer_start`: constant input 10000, `Apply(buf, 100, 200)` → `buf[0]` within one ramp step of 10000 and `buf[^1]` ≈ 20000 (±1); stereo pairs (even/odd index) get the same gain.
  - In the same file, `ScreenAudio` tests using the real Opus encoder (tone like `ScreenViewerSoundTests.Tone()`), two `ScreenAudio` instances on one `FakeTimeProvider` fed the same packets:
    - `ScreenAudio_at_100_matches_a_reference_exactly`.
    - `ScreenAudio_at_50_halves_the_reference` (±1).
    - `Level_set_before_sound_starts_applies_to_the_first_samples` (set `LevelPercent = 50` before `OnState(new AudioState(true))`).
    - `Level_changes_never_touch_sync`: record `OffsetMs`/`QueuedMs`, change `LevelPercent` 100→200→0 between reads and around a `Reset()`, assert both values equal those of a reference instance with no level changes.

- [ ] **Step 2: Run to verify they fail**
  Run: `dotnet test tests/Ferry.Screen.Tests --filter FullyQualifiedName~SoundGainTests`
  Expected: build error — `SoundGain` / `LevelPercent` not defined.

- [ ] **Step 3: Implement `SoundGain` and wire `ScreenAudio`**
  - `Apply`: if `from == to == 100` return untouched. Otherwise per stereo frame `i` of `n` frames, `g = (from + (to − from) · (i + 1) / n) / 100` (linear ramp ending exactly at `to`); `x = s · g / 32768`; if `g > 1` and `|x| > 0.8` apply the spec's tanh knee; convert back with `Math.Round`, clamp to int16. Both channels of a frame use the same `g`.
  - `ScreenAudio`: `private volatile int _level = 100, _applied = 100;` `LevelPercent` setter stores `SoundGain.Clamp(value)`. In `Read`, after `_buffer.Read(...)` and the underrun check: `var to = _level; SoundGain.Apply(stereo, _applied, to); _applied = to;`. Nothing else in `ScreenAudio` changes.

- [ ] **Step 4: Run to verify they pass**
  Run: `dotnet test tests/Ferry.Screen.Tests`
  Expected: all green (existing AvSync/JitterBuffer tests unchanged).

- [ ] **Step 5: Commit**
  `git add src/Ferry.Screen/Viewer/SoundGain.cs src/Ferry.Screen/Viewer/ScreenAudio.cs tests/Ferry.Screen.Tests/SoundGainTests.cs`
  `git commit -m "feat(screen): viewer sound level gain + soft limiter in ScreenAudio"`

---

### Task 2: Per-site saved level, carried to the viewer

**Files:**
- Modify: `src/Ferry.Core/Sites/Site.cs` (new `ScreenVolume`)
- Modify: `src/Ferry.Core/Sites/SiteStore.cs:86-87` (`UpdateScreen` gains `volume`)
- Modify: `src/Ferry.App/ViewModels/ScreenViewerViewModel.cs:17` (`ScreenViewerTarget` gains `Volume`)
- Modify: `src/Ferry.App/ViewModels/SitesViewModel.cs:40,48,139-146` (delegate gets a 4th `Action<int>`)
- Modify: `src/Ferry.App/AppServices.cs:75-82`, `src/Ferry.Mobile/Services/MobileComposition.cs:114-118` (pass the new callback through; `ScreenViewerViewModel` takes it in Task 3 — until then these two sites ignore it with `_`)
- Modify tests that construct `SitesViewModel` with a viewer delegate: `tests/Ferry.App.Tests/SitesViewModelTests.cs:176,200,224`, `tests/Ferry.App.Tests/OverviewViewModelTests.cs:45` (lambdas gain one `_`)
- Test: `tests/Ferry.App.Tests/SitesViewModelTests.cs`, `tests/Ferry.Core.Tests/` (the existing SiteStore test file that covers `UpdateScreen`/`ScreenMuted`; create `SiteStoreScreenVolumeTests.cs` if none)

**Interfaces:**
- Produces: `Site.ScreenVolume { get; init; } = 100;` (the `SoundGain` constants live in Ferry.Screen, which Core does not reference: use the literal 100 with a comment).
- Produces: `SiteStore.UpdateScreen(Guid id, int? port = null, string? fingerprint = null, bool? muted = null, int? volume = null)`.
- Produces: `ScreenViewerTarget(..., bool Muted = false, int Volume = 100)`.
- Produces: `SitesViewModel(..., Action<ScreenViewerTarget, Action<string>, Action<bool>, Action<int>>? viewScreen = null, ...)`; `ViewScreen` passes `site.ScreenVolume` and `volume => _store.UpdateScreen(site.Id, volume: volume)`.

- [ ] **Step 1: Write the failing tests**
  - Core: `ScreenVolume_round_trips_and_old_files_load_100` — save a site, `UpdateScreen(id, volume: 150)`, reload a new `SiteStore` from the same file → 150; write a JSON site entry without `ScreenVolume` → loads 100; `UpdateScreen(id, muted: true)` leaves volume 150.
  - App: `Screen_level_is_remembered_per_site` (mirror of `Screen_mute_is_remembered_per_site`): first open `Target.Volume == 100`; `SaveVolume(150)` persists; next open of that site = 150, other site = 100.
  - App: `Out_of_range_saved_level_is_clamped_when_opening` — store a site with `ScreenVolume = 999` (via `UpdateScreen`) → `Target.Volume == 200`; `-5` → 0. (Clamp in `SitesViewModel.ViewScreen` with `Math.Clamp(v, 0, 200)`; the authoritative clamp stays `SoundGain.Clamp` in Task 1.)

- [ ] **Step 2: Run to verify they fail**
  Run: `dotnet test tests/Ferry.Core.Tests --filter ScreenVolume` and `dotnet test tests/Ferry.App.Tests --filter "Screen_level|Out_of_range_saved_level"`
  Expected: build errors — `ScreenVolume`, `volume:`, 4-argument delegate not defined.

- [ ] **Step 3: Implement** the members listed under Interfaces; update the two composition roots and the four test lambdas.

- [ ] **Step 4: Run to verify they pass**
  Run: `dotnet test tests/Ferry.Core.Tests` and `dotnet test tests/Ferry.App.Tests` and `dotnet test tests/Ferry.Mobile.Tests`
  Expected: all green.

- [ ] **Step 5: Commit**
  `git commit -am "feat(sites): remember the viewer sound level per site"` (add the new test file first if created)

---

### Task 3: View model — SoundLevel, debounced save, flush on close

**Files:**
- Modify: `src/Ferry.App/ViewModels/ScreenViewerViewModel.cs` (constructor, new property, save timer, `DisposeAsync`)
- Modify: `src/Ferry.App/AppServices.cs`, `src/Ferry.Mobile/Services/MobileComposition.cs` (pass `saveVolume:` now)
- Test: `tests/Ferry.App.Tests/ScreenViewerSoundTests.cs` (Rig gains `SavedVolume` list and a `volume` ctor arg)

**Interfaces:**
- Consumes: `ScreenAudio.LevelPercent` (Task 1), `ScreenViewerTarget.Volume` (Task 2).
- Produces: constructor parameter `Action<int>? saveVolume = null` added **last** (after `log`), so existing positional calls compile.
- Produces: `[ObservableProperty] public partial int SoundLevel { get; set; }` initialised from `SoundGain.Clamp(target.Volume)`; `public string SoundLevelText => $"Sound level {SoundLevel} %";` (notify on change); `public const int SaveVolumeDebounceMs = 1000;` `[RelayCommand] void ResetSoundLevel()` → `SoundLevel = 100`.

- [ ] **Step 1: Write the failing tests** (in `ScreenViewerSoundTests`)
  - `Level_from_the_site_reaches_the_sound`: Rig with `volume: 50`, sound on, 20 steps → pulled samples' peak ≈ half of a `volume: 100` rig's peak (±10 %).
  - `Level_is_saved_once_after_the_debounce`: set `SoundLevel` 120, 150, 180 within 300 ms of fake clock → `SavedVolume` empty; advance clock 1000 ms → `[180]`.
  - `Closing_inside_the_debounce_saves_once`: set 150, `DisposeAsync()` before the clock passes 1000 ms → `[150]`; advance clock 2000 ms → still `[150]`.
  - `Unchanged_level_is_not_saved_on_close`: open, close → `SavedVolume` empty.
  - `Level_and_mute_stay_independent`: mute, set level 150, step → output silent, `SavedMuted == [true]`; unmute → plays, peak > a 100 % rig's peak; `SavedMuted == [true, false]`.
  - `Level_text_and_reset`: `SoundLevelText == "Sound level 150 %"`; `ResetSoundLevelCommand` → 100.

- [ ] **Step 2: Run to verify they fail**
  Run: `dotnet test tests/Ferry.App.Tests --filter ScreenViewerSoundTests`
  Expected: build errors — `saveVolume`, `SoundLevel` not defined.

- [ ] **Step 3: Implement**
  - Constructor: store `_saveVolume`; `SoundLevel = SoundGain.Clamp(target.Volume)` before `_audio` is used; `_audio?.LevelPercent = SoundLevel`.
  - `OnSoundLevelChanged`: clamp, set `_audio.LevelPercent`, mark pending, schedule one save with `Task.Delay(TimeSpan.FromMilliseconds(SaveVolumeDebounceMs), _time, _life.Token).ContinueWith(... _ui.Post(FlushVolume))` — same shape as the monitor-select debounce (`_selectScheduled`); while a save is scheduled, later changes only update the pending value.
  - `FlushVolume()`: if pending, clear it and invoke `_saveVolume(SoundLevel)`.
  - `DisposeAsync`: call `FlushVolume()` before `_life.Cancel()`.
  - Composition roots pass `saveVolume:` from the `SitesViewModel` callback.

- [ ] **Step 4: Run to verify they pass**
  Run: `dotnet test tests/Ferry.App.Tests` and `dotnet test tests/Ferry.Mobile.Tests`
  Expected: all green.

- [ ] **Step 5: Commit**
  `git commit -am "feat(viewer): sound level property, debounced per-site save"`

---

### Task 4: Sliders on both viewers, docs, version 0.12.1

**Files:**
- Modify: `src/Ferry.App/Views/ScreenViewerWindow.axaml` (slider right of `MuteButton`; shift Refresh/Disconnect columns), `ScreenViewerWindow.axaml.cs` (double-click → `ResetSoundLevelCommand`)
- Modify: `src/Ferry.Mobile/Views/ViewerView.axaml` (slider in the `HasSound` StackPanel next to Mute/Unmute)
- Modify: `docs/USER-GUIDE.md` (remote screen sound section: one paragraph on Sound level, 0–200 %, per site, 0 % ≠ Mute), `README.md` if it lists viewer controls, `Directory.Build.props` (`<Version>0.12.1</Version>`)
- Test: `tests/Ferry.App.Tests/ScreenViewerSoundTests.cs`, `tests/Ferry.Mobile.Tests/ViewerTests.cs`

**Interfaces:**
- Consumes: `SoundLevel`, `SoundLevelText`, `ResetSoundLevelCommand`, `HasSound` (Task 3).
- Produces: desktop `Slider x:Name="SoundLevelSlider"` (Minimum 0, Maximum 200, `Value` two-way bound to `SoundLevel`, Width ~100, `ToolTip.Tip="{Binding SoundLevelText}"`, `IsVisible="{Binding HasSound}"`, Style C tokens like the other toolbar controls); phone `Slider x:Name="SoundLevelSlider"` same bindings, sized for touch.

- [ ] **Step 1: Write the failing tests**
  - Desktop `[AvaloniaFact] Sound_level_slider_shows_with_sound_and_sits_right_of_mute`: hidden before `AudioState(true)`, visible after; its left > `MuteButton` right and < `RefreshButton` left; setting `Value = 150` → `Vm.SoundLevel == 150` and tooltip `"Sound level 150 %"`; status line still ends left of Mute (existing assertion keeps passing at 480 px width).
  - Desktop `[AvaloniaFact] Double_click_resets_the_level_to_100`: `SoundLevel = 150`, raise `DoubleTapped` on the slider → 100.
  - Phone: extend `Viewer_states_render` (or a new `[AvaloniaFact]`): no slider while no sound; after `AudioState(true)` the `SoundLevelSlider` is effectively visible at 915×412 and setting it to 50 sets `viewer.SoundLevel`.

- [ ] **Step 2: Run to verify they fail**
  Run: `dotnet test tests/Ferry.App.Tests --filter "Sound_level_slider|Double_click_resets"` and `dotnet test tests/Ferry.Mobile.Tests --filter ViewerTests`
  Expected: FAIL — `SoundLevelSlider` not found.

- [ ] **Step 3: Implement** the two sliders, the double-tap handler, the docs paragraph and the version bump.

- [ ] **Step 4: Full verification**
  Run: `dotnet build Ferry.sln -c Release` → 0 warnings; `dotnet test Ferry.sln` → all green; `dotnet list Ferry.sln package --vulnerable --include-transitive` → none; Android: `dotnet build src/Ferry.Android -c Release` (env per README) → builds.
  Expected: as stated; record test counts per project.

- [ ] **Step 5: Commit**
  `git commit -am "feat(viewer): sound level slider on desktop and phone; 0.12.1"`

---

## Owner check (real hardware, after the build)

From the spec: host volume low (amp setup) → viewer at 200 % is clearly louder and a loud song doesn't crackle; 100 % sounds like 0.12.0; the slider value survives a reconnect; phone: same, and the hardware volume keys still work on top. If 200 % is still too quiet, the next step is the spec's "Later" host gain (own design).
