# What AirPilot did on Windows

On December 17, 2026, the local command parser and Windows executor completed **90 of 90 actions** against real controls in dedicated Windows Forms processes. Those are 30 distinct actions run three times on one Windows x64 desktop, build 26300. The test uses fixed bilingual commands. No language model or speech recognition is involved.

## What counted as a pass

The target app records its own events. The test checks the recorded text, button, checkbox or list position independently of AirPilot's return code. A button invocation alone cannot tell AirPilot whether an application completed its task. In normal use the UI asks you to verify that outcome.

| Local commands | Actions passed | Independent evidence |
| --- | ---: | --- |
| Fill, append, replace, follow-up edits | 48 / 48 | Exact field contents, including Chinese, emoji, punctuation and a Windows line break |
| Toggle checkboxes | 12 / 12 | The named checkbox changed to its expected state |
| Click buttons | 12 / 12 | Exactly one callback on the expected button |
| Scroll up, down and repeat | 18 / 18 | Exact wheel delta and movement of the first visible row in the expected direction |

Examples include `在标题填入晨间记录`, `Fill Notes with Team planning`, `change to Design Review`, `切换开关置顶`, `点击校验按钮` and `再来一次`. The [full sequence](../tests/NativeMatrix.cs) also checks that six point or highlight requests resolve to the intended field without posting input.

The 95th percentile for **window inspection, local parsing and validation** was 201 ms across the final 90 calls, using the nearest rank. An earlier run measured 250 ms. This interval starts before a fresh, image-free UI Automation snapshot and ends after validating the parsed step. It excludes painting the preview, user review, execution and application response.

## What the Windows tests caught

- A standard multiline EDIT may expose a UI Automation document without a writable ValuePattern. The [classic edit path](../src/Native/ClassicEdit.cs) recognizes specific native controls, checks that they are editable and uses the control's own undoable replacement operation. The fixture observed an intermediate empty notification before each of four replacements per run. Each final value had to match exactly. A write with an uncertain result is never replayed automatically.
- The scroll API accepts wheel notches. Windows receives a signed delta of −120 for one downward notch. The [smoke test](../tests/NativeSmoke.cs) recorded first-visible row indices of 24 → 27 → 24 → 33 for one notch down, one up and three down. The number of rows per notch depends on Windows and application settings.

## Boundary checks

All **20 rounds** passed each of the following checks.

1. Two processes with the same executable name and title remained distinct.
2. After preview, the test form moved its active control from Notes to the adjacent title field. The named edit still changed only Notes.
3. A pre-canceled edit produced no target event.
4. A second edit using the stale snapshot was refused.
5. A simulated password control and its test value were absent from the returned table. Its presence suppressed the entire JPEG, and unbound scrolling was refused.
6. A delayed action was rejected after its target closed. The other same-name process recorded no mutation.

The separate smoke run verified focus, **Ctrl+A**, Unicode typing and a physical pointer click on the test checkbox. The unprotected window produced a JPEG with the window's physical dimensions. A dense fixture placed an API-key field after 456 labels. The executor limited the control table to 450 entries and withheld the entire image, since it could not check every remaining field.

## Reproduce locally

From the project root in PowerShell on an unlocked interactive Windows desktop, run each script separately. The tests compile their own harness with the system .NET Framework compiler. The test windows contain only synthetic data.

```powershell
.\tests\NativeMatrix.ps1
.\tests\NativeSmoke.ps1
```

For the optional foreground check, leave the mouse and keyboard idle. This test moves the pointer and types inside its dedicated window.

```powershell
.\tests\NativeSmoke.ps1 -Drive
```

These scripts exercise the [native engine](../src/Native/) directly. They do not measure model accuracy, approval UI latency, live microphone performance, long-running tasks, or compatibility with every application. Custom-drawn credentials may lack accessibility metadata. Some protected or GPU-rendered windows return blank images. Inspect the selected window before sharing it with a model.

## Foreground form plans

In Drive, a local plan of 2–12 steps can offer a separate **Drive all** button. Each field must be empty, uniquely named, writable and readable. Each entry is limited to 128 UTF-16 code units. A named button may be the last step. Review the full text and the destination before approving. An invoked button still requires a result check in the app.

The first step may bring the target forward from AirPilot. Later steps require the last verified field to retain focus. Each Unicode scalar is sent as one tagged batch, with a new control-tree check before dispatch and an exact read-back afterwards. A changed prefix, a protected field, a focus change or an unavailable input monitor stops the sequence. A stop never rolls back an edit. Check unverified steps before retrying.

The following tests have no global input sender. The last one opens a private Edge profile, activates the form and changes focus. Its keyboard substitute validates the key records, then writes only the corresponding prefix into the disposable field through UI Automation. A final Save action invokes the fixture button. Simulated interruptions use no global hooks.

```powershell
.\tests\SequenceTests.ps1
.\tests\DriveGuardTests.ps1
.\tests\RunProgressTests.ps1
.\tests\BrowserLab.ps1 -DriveSignalCase (324..337)
```

**Attended checks use real keyboard input.** Run one case at a time on a dedicated desktop. Choose `zh` or `en`, enter the displayed request, consent to temporary input monitoring and click the production group approval. Stay still until the cue. For 24, keep moving the mouse for at least three seconds. For 25, hold Shift until prompted to release it, then select the separate test editor and type `abc`. Shift triggers the interruption. The three characters check that the editor receives only manual input. Click Stop when prompted and wait for the five-second check.

```powershell
.\tests\BrowserLab.ps1 -Language en -TakeoverCase 24 -AttendedDrive
.\tests\BrowserLab.ps1 -Language en -TakeoverCase 25 -AttendedDrive
```

Record these results separately from the background `-ManualTakeover` cases and from the [emulated runs](parity.md#前台连续执行). A missed cue, a missing group approval, injected interference or an unverified first step invalidates the trial.
