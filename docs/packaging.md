# AirPilot for Windows x64

## Run without installing

1. Obtain the ZIP and its accompanying `.zip.sha256` file from a trusted build. In PowerShell, compare `Get-FileHash .\AirPilot-0.1.0-win-x64.zip -Algorithm SHA256` with the digest. A matching hash checks file integrity. The binaries and scripts are unsigned.
2. Extract the whole ZIP into a folder you control. Read `START-HERE.txt` and open `AirPilot.exe`. The practice note works offline. Run `.\AirPilot.exe --demo` to open it directly.
3. Keep Windows security and script policies enabled. Portable use requires no installer, administrator access, package manager or policy change.

Use Windows 10 or 11 x64 with .NET Framework 4.8. The [voice guide](voice.md) covers optional speech components. The second executable is the optional [MCP helper](bridge.md).

## Optional per-user install

Quit AirPilot from the tray and close any running MCP helper before installing or updating. In PowerShell, run the following from the extracted ZIP.

```powershell
.\Install.ps1 -WhatIf
.\Install.ps1
```

Review the proposed paths and confirm when ready. By default this installs to `%LOCALAPPDATA%\Programs\AirPilot` and creates one current-user Start menu entry. It leaves PATH, registry startup entries and system folders alone. If Windows blocks a script, use the portable app under your existing policy.

- Choose a dedicated empty folder with `-InstallDir 'D:\Apps\AirPilot'`. Use `-NoShortcut` to skip the shortcut.
- To update, run the new package's installer with the same options. The script checks the manifest, stages files, preserves unrelated files and refuses to overwrite modified program files. After a failed update inspect any retained `.setup-*` folder before removing it.
- To uninstall the default copy, run the script **inside the installed folder** and confirm. An installation using a custom `-ShortcutDir` needs that same argument during removal.

```powershell
& "$env:LOCALAPPDATA\Programs\AirPilot\Uninstall.ps1"
```

The uninstaller checks managed files before removing them and preserves unrelated files. Both portable and installed copies use the same per-user settings in `%LOCALAPPDATA%\AirPilot`. Removing the program leaves those settings intact, including any saved provider credentials and optional history.

## Build, verify and package

Run these commands from the repository root on Windows.

```powershell
.\build.ps1
.\tests\ModelTests.ps1
.\tests\BridgeTests.ps1
.\tools\Package.ps1
.\tests\PackagingTests.ps1
```

The packager reads the compiled files in `out` and writes the ZIP and SHA-256 sidecar under `dist`. It includes only the two executables, license, quick start, install and removal scripts, and an internal SHA-256 manifest.

The packaging test installs only under a unique `.build\package-*` scratch folder. It verifies checksums, the package allowlist, a shortcut in a test directory, an update, rollback on a simulated sharing violation, modified-file guards, and preservation of user-created files during uninstall. The [Windows workflow](../.github/workflows/windows.yml) runs the same commands and uploads a build artifact for 14 days. Publishing a release is a separate step.

## 中文安装说明

核对压缩包的 SHA-256 后完整解压，直接启动 `AirPilot.exe`。便携模式无需安装或更改系统安全设置。可选的 `Install.ps1` 默认安装到当前用户的应用目录并创建一个开始菜单快捷方式。更新前请从托盘退出应用并关闭 MCP 助手，再用相同选项运行新包中的安装脚本。

卸载时运行安装目录里的 `Uninstall.ps1` 并确认。脚本仅移除经校验的程序文件与对应快捷方式，保留个人配置、保存的凭据、可选历史和其他用户文件。
