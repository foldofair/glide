# How Glide is built

For a walkthrough with pictures, open [how-glide-works.html](how-glide-works.html) in your browser. How it looks and moves is in [design.md](design.md).

| Folder | What is in it |
|---|---|
| `src/Core` | The task loop, the safety rules, the connection to Claude Code, the live view, mouse and keyboard, voice, notes, settings, log |
| `src/App` | The windows and the blue shape. `Look.cs` holds the colours, `Body.cs` the movement, `Paint.hlsl` and `Paint.cs` the grain and the haze. |
| `src/Sandbox` | The practice window |
| `tests` | The tests |
| `docs` | The illustrated walkthrough, the design rules, and a list of things to try |
| `art` | How the icon and the small microphone were made |

How a step travels:

1. Glide starts Claude Code in the background as soon as you begin to speak or type, and passes on your words with a picture of the screen. It uses Claude Sonnet 5.6, or Claude Opus 5.6 if you pick that in Settings.
2. Claude Code gets exactly one tool, and that tool belongs to Glide. Claude Code's own tools for files and commands are off, and so are its settings, notes and saved conversations.
3. Claude calls that tool with the actions it wants, such as a click and some text. The call goes over a private connection on this PC that only this Claude Code can use.
4. The safety rules look at each action. Glide runs it, sends Claude back to look again, or refuses.
5. Steps that do no harm begin while Claude is still writing the rest: pointing, scrolling, choosing something in a list, clicking into a box and typing there. Everything else, such as pressing a button or Enter, waits until the whole reply has arrived, has ended normally, and is covered by your plan. If a reply breaks off, nothing more of it is carried out, and Claude is told what was already done.
6. Glide sends back the result with what has changed on the screen, and Claude goes on from there.

If a safety check at Anthropic stops a reply, Claude Code tries again and may go on with another Claude model. Glide tells you when that happens.
