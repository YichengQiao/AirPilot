# Windows application compatibility

On 17 December 2026, AirPilot passed **11 of 11** checks in Microsoft Edge 159.0.4402.55 and **7 of 7** in the open-source [simple-notepad editor](https://github.com/Lavertis/simple-notepad/tree/d61dfbb5d98a5c3fd9fef542807b5dd59e1e6a96). These results cover one Windows 11 x64 computer, build 26300.10253, with one display and a reported 120 DPI desktop setting (125%). The editor is a WinForms application with a native multiline text control. Microsoft’s packaged Notepad 11.2609.11.0 was left unopened because this test could not guarantee an isolated session.

The run used synthetic English and Chinese text, the local command parser and background execution. It bypassed the cockpit and speech recognition. No microphone, model, live site or user document participated. The [practice workflows](../tests/InteractiveTests.cs) cover the cockpit separately.

## Reproduce the checks

Run one desktop suite at a time on an unlocked test desktop. The applications may take focus while launching. Leave their windows untouched. The harness does not simulate keyboard or mouse input.

```powershell
# Edge only, using the installed browser and a local HTML file
.\tests\AppTests.ps1

# Edge and the optional open-source editor
.\tests\AppTests.ps1 -Editor

# Optional editor only
.\tests\AppTests.ps1 -EditorOnly
```

The [runner](../tests/AppTests.ps1) compiles the current AirPilot sources with the .NET Framework compiler. The optional editor requires one download of a pinned GitHub archive. The script checks SHA-256 hashes for five source files and compiles only those files. It expands expression-bodied members for C# 5 and omits the icon and About illustration. It does not run any executable from the archive. The editor and its sources stay under the ignored `.build/apps` directory, outside the release package.

Each Edge run uses a randomly named directory under `.build/apps/edge-<id>` for a temporary browser profile and a copy of the [offline form](../tests/AppForm.html). The page prevents external requests and form submission through its content security policy. Edge may still run its own background services. The script declines a managed `UserDataDir` policy. The [harness](../tests/AppTests.cs) binds the test process, start time, executable path and unique page title. If Edge relaunches, it also checks the direct child process and the two unique launch arguments. It closes its test children and attempts to remove only that run's scratch directory. An interrupted run or a file lock can leave the directory behind. Later runs never reuse or clean up earlier profiles.

## Observed outcomes

The final combined run recorded nine successful edit or control scenarios, seven expected refusals and two read-only previews. The checked fields, checkbox, local review count and same-name editor showed no unexpected writes. Each duration is one wall-clock sample for a test case including its assertions and read-backs. Browser startup and the initial wait for the form are excluded. These numbers cannot predict spoken-command latency.

| # | App and check | Observed result | ms |
| --- | --- | --- | ---: |
| 1 | Edge preview | Topic stayed empty | 75 |
| 2 | Cancel before dispatch | Cancelled, no write | 74 |
| 3 | Fill Topic with Schedule | Page reported an input event and the value | 309 |
| 4 | 改成周一早会 | Topic changed to 周一早会 | 214 |
| 5 | Append a time | Topic ended in · 09:30 | 219 |
| 6 | Apply stale approval and resolve a stale follow-up | Both refused after value drift | 163 |
| 7 | 在备注填入测试一组 | 备注 changed, Topic stayed intact | 225 |
| 8 | Toggle Pin draft | Page reported pinned | 286 |
| 9 | Click Review draft | Local review count reached one and remained there | 496 |
| 10 | Replace the HTML input with an identical clone | Old approval refused despite identical public properties | 286 |
| 11 | Insert a synthetic password field | Old approval refused, image and protected contents withheld | 416 |
| 12 | Editor preview | Document stayed empty | 1,135 |
| 13 | Cancel before dispatch | Cancelled, no write | 450 |
| 14 | Write 练习笔记 to one of two same-name editors | Only the selected instance changed | 1,484 |
| 15 | Append English text and an emoji | Full Unicode value matched | 903 |
| 16 | Apply approval from before the append | Refused, appended text preserved | 874 |
| 17 | Replace with two lines | English and Chinese separated by CRLF | 1,447 |
| 18 | Close selected editor before dispatch | Refused, surviving editor stayed empty | 513 |

### Regression found in Edge

Edge already reported a sensitive surface on this machine, so AirPilot withheld its screenshot from the start. An early run showed that a new password control could appear while the sensitivity flag stayed true. An older approval for the ordinary Topic field still executed. AirPilot now compares the private UI Automation identities of protected controls as part of the surface check. Case 11 repeated the change and verified that the earlier approval failed and Topic stayed intact. Protected field values and names are excluded from the public snapshot.

### Next checks

Repeat on a second computer and with Microsoft Notepad in an isolated Windows test account. Exercise actual tab changes and navigation in a full browser window. The identical-input replacement in case 10 exercises a DOM update within a single page. It leaves browser tabs, cross-origin navigation, mixed DPI, microphone input and foreground takeover untested. For independent tests of native fixtures, see the [native test report](native-tests.md).
