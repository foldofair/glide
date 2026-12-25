# Helping with Glide

You need Windows and nothing else. `build.cmd` uses the C# compiler that comes with Windows, so the code is C# 5 for .NET Framework 4.8, without packages.

```
build.cmd                builds bin\Glide.exe
test.cmd                 safe while you work: no internet, microphone, mouse or keyboard
test.cmd --live          real mouse and keyboard for about a minute, in the practice window only
test.cmd --speed         fails if understanding speech takes much more of the PC again than it has to
test.cmd Policy          only tests whose name contains "Policy"
```

Leave the mouse and keyboard alone during `--live`. Tests can fail otherwise. The voice tests use speech that Windows makes itself, and are skipped until the speech engine has been downloaded. Tests that need Claude Code are skipped if it is not on the PC.

No test uses your sign-in or your plan, or contacts Anthropic. Many of them run the real Claude Code with a made-up sign-in, and a stand-in on this PC plays Anthropic's part.

If Glide is open when you build, the new version waits. Start Glide once more, and it changes over by itself.

## What is welcome

- **A report** of something that went wrong, with the app, the screen's scaling, and what you said. `%LOCALAPPDATA%\Glide\log\glide.log` holds no words, names or pictures, but read it before you share it.
- **A fix,** with a test that fails without it.
- **Something faster or lighter,** with numbers from before and after, measured the same way.

For anything larger, open an issue first, so that nobody works for nothing.

## What stays as it is

- Glide does what it is told and does not ask back, unless the user chose that in Settings.
- What the user says is not written on the screen while they speak.
- No click may be needed to be understood.
- No key, token or sign-in ever passes through Glide, and no word or picture ends up in the log.
- No telemetry.
- No way round anti-cheat software, password managers, Windows security prompts or bot checks.
- Speech is understood on the PC.
- The look follows [docs/design.md](docs/design.md).
