# Changelog

## 1.0.0 - 2026-12-01

First public release.

### Added

- Two operating modes: Ask, which works without access to local project files, and Work, which runs the agent inside a selected working directory.
- Visual answers rendered locally from the constrained KROKI vector format.
- File and project operations: reading, creating and modifying files, project search, commands through `cmd.exe`, test runs and web page retrieval.
- Confirmation before writing files and running commands, file snapshots and rollback of the most recent group of changes.
- Auto-accept mode in settings.
- Vision module with screen capture, image opening, OCR and sending images to the model.
- English and Russian interface languages.
- Update checks against GitHub Releases.
- Installer for Windows 10 version 1809 (build 17763) and later, x64.

### Notes

- Illustration quality and detail depend on the selected model.
- Application data is stored in `%LOCALAPPDATA%\Kroki`, file snapshots in `.kroki` inside the working directory.
