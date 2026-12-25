<p align="center"><img src="art/glide-512.png" width="88" alt=""></p>
<h1 align="center">Glide</h1>
<p align="center"><b>Say it, and Claude does it on your Windows PC.</b><br>An open-source voice and screen agent. It runs on your PC, with your own Claude plan.</p>
<p align="center"><img src="docs/glide.gif" width="760" alt="A small blue dot opens into a soft blue shape and listens. A part of it goes along with the pointer, and then it comes back with the result."><br><sub>Glide's own drawing and movement, played over a painted mail app.</sub></p>

You talk, Claude looks at the screen, and the mouse and keyboard move until the task is done. There is no window in the way, only a small blue dot that answers to "Hey Glide".

Glide is a project, not a service. You get the code, you run it on your own PC, and it works with the Claude account that you signed in to yourself. There is no Glide account and no Glide server.

It began because [Freefall](https://github.com/walidboulanouar/freefall) worked so well on a Mac, and Windows deserved the same. It shares no code with Freefall or with OpenAI's Skydive, and it is not connected with either of them, or with Anthropic.

> **Early version.** It has run on very few PCs so far. Watch it work, and start with things that are easy to undo.

## Install

You need:

- Windows 11, or Windows 10 version 2004 or later
- [Claude Code](https://code.claude.com/docs/en/setup) 2.1.354 or later. The Claude desktop app brings it along, and Glide finds it by itself.
- a Claude Pro plan or higher

**In one line.** Paste this into PowerShell. It downloads the latest release, checks its SHA-256, and puts Glide into the Start menu. It needs no administrator.

```powershell
irm https://raw.githubusercontent.com/foldofair/glide/main/install.ps1 | iex
```

**From the code.** There is nothing to set up first. Glide uses no packages, and Windows brings the compiler along.

```powershell
git clone https://github.com/foldofair/glide
cd glide
.\run.cmd
```

**By hand.** Take `Glide-windows-x64.zip` from the [latest release](https://github.com/foldofair/glide/releases/latest), unpack it into a folder of your own and start `Glide.exe`. To check it first, compare `Get-FileHash Glide-windows-x64.zip` with the line in `SHA256SUMS`.

Glide is not signed. Windows may warn you about it, and Smart App Control, if it is on, may block it.

**To update,** run the same line again. If Glide is open, start it once more afterwards, and it changes over by itself.

## The first minute

1. Start Glide. It listens right away, so Windows shows that your microphone is in use.
2. If Claude Code has no sign-in on this PC yet, Glide opens its settings. **Sign in** starts Claude Code's own sign-in in your browser. If the browser shows you a code, paste it into the small window that opened with it, and nowhere else.
3. Look under **Voice**. If it does not say "Ready", press **Download it** (about 0.5 GB, once). From then on, speech is understood on your PC.
4. Say "Hey Glide, open YouTube and play some rain sounds."

Then just go on talking. To stop it, press Esc twice or say "stop". Esc once makes it wait.

To see it first, press **Watch the demo**. It runs a fixed script in a harmless practice window, needs no sign-in and sends nothing.

[Using Glide](docs/using-glide.md) has the rest: notes, writing on the screen, one app instead of the whole screen, and all the keys.

## How it works

1. Your voice becomes text on your PC.
2. Glide starts the Claude Code that is on your PC, unchanged, and gives it your words and a picture of the screen.
3. Claude Code gets a single tool: this screen, this mouse, this keyboard. Its own tools for files and commands are off.
4. Each step Claude wants goes through safety rules that are part of Glide. Right before a click, Glide checks once more what is under the pointer.
5. Claude sees what has changed on the screen, and goes on until the task is done.

There is an [illustrated walkthrough](docs/how-glide-works.html) (download it and open it in your browser) and [a page on how it is built](docs/how-it-is-built.md).

## Your own plan

Glide has no key and no login of its own. It uses the Claude Code that you installed and signed in to, and counts toward the same 5-hour and weekly limits as the rest of your Claude use. Once Claude reports it, the window shows how much of them is used.

Every reply and every picture of the screen counts, so Glide sends as little as it can:

- After a step, Claude gets only the parts of the screen that have changed, and no picture at all if nothing has.
- Claude does things that are alike in one go, such as reading several chats, instead of asking for a new picture after each.
- A long conversation ends with its task. The next one begins with a short record of what was said, without the old pictures. The same happens after five minutes of rest.

In a painted chat app with six everyday tasks (reading, archiving, replying) this halved the use, measured by Anthropic's prices for the same work: from 0.39 to 0.19 dollars, with every task still done right in about the same time. How the plan itself counts is not public, and apps that change all of the screen at once save less.

- **No API key.** Keys that are set on this PC are hidden from Claude Code. If Claude Code would use one anyway, Glide refuses to work.
- **No paid extra usage.** This is an option at [claude.ai/settings/usage](https://claude.ai/settings/usage) called "Usage credits". If it is on, Glide stops after Claude's first reply. It cannot know earlier than that, so it may have begun to fill in a box by then, and if your plan's limit is already used up, that one request can cost something. The same goes for one more reply if you switch it on in the middle of a task.
- **What Anthropic says.** You may sign in to the unmodified Claude Code with your own plan. Developers may not offer a Claude.ai login in their own apps, or route requests through the plans of their users. Glide never sees, keeps or passes on your sign-in. But [the rules](https://code.claude.com/docs/en/legal-and-compliance) do not say how they apply to a free program that starts your own Claude Code. Please read them and decide for yourself.

## What leaves your PC

- **Sign-in:** Claude Code handles and keeps it, in `%USERPROFILE%\.claude`. Glide never reads, copies or logs it. **Sign out** is in Settings. You can also end it at [claude.ai/settings/claude-code](https://claude.ai/settings/claude-code).
- **Screenshots and instructions:** sent to Anthropic while a task runs. They are not saved on this PC. Close anything private first, or limit the task to one window. Your [privacy settings](https://claude.ai/settings/data-privacy-controls) decide whether Anthropic may use them to improve its models. If you allow that, it keeps them for up to five years, otherwise for 30 days.
- **Live view:** stays in the memory of this PC and is not saved.
- **Voice:** understood on this PC. No sound is sent or stored. The microphone opens when Glide starts and whenever you call it. Its sign is filled for as long as it is open. Until you say "that's all", every sentence that sounds like an instruction goes to Claude as text. After that Glide rests: the microphone is still open, but only for the name, and for "stop", "pause" and "go on" while a task runs. Everything else is checked for the name on this PC and forgotten at once, and nothing of it goes to Claude. The same happens if Glide notices three times in a row that you are talking to somebody else. To close the microphone, press the cross on the resting dot. If you do not want Glide to start by listening, change "listening right away" in Settings. To take a video out of what the microphone hears, Glide also looks at the sound this PC is playing. Only the last eight seconds of it are in memory, and nothing of it is stored, written down or sent.
- **Notes:** `%LOCALAPPDATA%\Glide\notes.txt` has what you asked Glide to keep, as plain text, until you have it taken out. Glide notes nothing by itself. All of it goes to Claude with the first thing you say in a conversation, so that it can answer at once. Do not keep passwords there.
- **Log:** `%LOCALAPPDATA%\Glide\log\glide.log` lists kinds of steps, rules, answers and token counts. It leaves out instructions, typed text, notes, window names and screenshots. It stays on this PC.

There is no telemetry, and Glide does not look for updates.

**To remove Glide,** sign out in Settings and run the line below. Your notes and settings stay in `%LOCALAPPDATA%\Glide` until you delete that folder. If you built it from the code, quit it and delete its folder instead.

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/foldofair/glide/main/install.ps1))) -Uninstall
```

## What it does without asking

These rules are part of the app. Claude cannot change them, and nothing on the screen can either.

**It just does** what you say, and asks nothing. "Tell Dana I'm running late" means that the message is written and sent. "Write a reply, but don't send it" is respected, too.

**Claude looks twice** at a step that sends, deletes, installs or runs something your words did not mention. Glide holds that step back once and has Claude compare it with what you said. You see none of that. It is there because a web page or a mail can contain instructions of its own.

**Money needs your word.** "Order two pizzas" orders them. If you only said "put it in the cart", Glide leaves everything ready and tells you. A "yes" or "order it" is then enough.

**It announces for 2 seconds** what cannot be taken back: paying, and deleting for good. Esc keeps it from happening.

**It leaves to you** what goes into password boxes, and does not touch password managers, Windows security prompts, programs that run as administrator, or its own windows. For a password it waits until you have typed it, then goes on by itself.

If you would rather be asked, press "never asks" in Settings and choose when: about anything you did not ask for, before anything with consequences, or before every step. You can also switch off the mouse, keyboard or scrolling there, or have it show only the first step and carry out nothing.

The rules lower the risk but cannot remove it.

## Next to Freefall

As of 26 December 2026, going by Freefall's own pages for version 0.3.1.

| | Glide | Freefall |
|---|---|---|
| Made for | Windows | Mac, with Windows and Linux as a preview |
| On Windows | a shape on the screen, by voice or typed | from the command line |
| Claude | your plan, through your own Claude Code | with an API key |
| Other models | none | many, also local ones, and a ChatGPT plan through the Codex CLI |
| Speech to text | on your PC | on your computer or in the cloud |
| Asks before it sends or deletes | only if you want it to | yes |
| Can be used by other agents (MCP) | no | yes |
| Licence | MIT | MIT |

If you have a Mac, or want to pick your model, take Freefall.

## Known limits

- **Hardly tried yet:** other microphones and voices, writing on the screen in everyday use, and more than one monitor. Most of it ran on one 4K screen at 150% scaling.
- **English only.** The speech model knows no other language, and writes nonsense when it hears one. The rules about sending, deleting and so on know English words. With apps in other languages, Claude does not look twice.
- **Glide rests while VALORANT is open.** The game's anti-cheat makes Windows refuse the mouse and keyboard input of every other program. Glide tells you so, keeps what you said for two minutes, and starts it by itself once the game is closed. It does not look for a way round this, because [Riot does not allow programs that act for you](https://support.riotgames.com/en-us/riot/events/third-party-applications) while you play. Close other games with anti-cheat software before you use Glide, too.
- **Names can go wrong.** Unusual names are what the speech model gets wrong most often. Check them when it matters.
- **Some apps say little about themselves.** If Windows cannot tell what a button is, Glide goes by the note Claude gives for the step.
- **Memory.** With speech switched on, Glide uses about 0.7 GB more.
- **Overlapping windows show.** With a single app selected, another window lying on top of it is still in the picture.
- **Long tasks use more of your plan with every step,** because every request carries the earlier pictures of the same task. Several shorter requests take less than one very long one.
- **Between tasks Glide keeps the words, not the pictures.** If a later request is about something that was only to be seen on the screen, Claude has to look again.
- **The blue shape does not appear** in screenshots, recordings or screen sharing. That keeps it out of Claude's way. What Glide writes on the screen for you does appear there.
- **Updates of Claude Code** can change how it talks to Glide. Glide then stops and says so instead of guessing.

## Help build it

Reports from other PCs help most: other screens, microphones, voices and apps. [CONTRIBUTING.md](CONTRIBUTING.md) says how to build and test. Please report security problems [privately](SECURITY.md).

## Licence

[MIT](LICENSE). Claude and Claude Code belong to Anthropic.

Glide downloads these into `%LOCALAPPDATA%\Glide\speech` when you ask for it. It checks that each file is exactly the one it was tested with.

| Part | What it does | From | Licence |
|---|---|---|---|
| [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) 2.0.4 | runs the speech model | github.com/k2-fsa/sherpa-onnx | Apache 2.0 |
| ONNX Runtime | comes with sherpa-onnx | the same download | MIT |
| [Parakeet Unified EN 0.6B](https://huggingface.co/nvidia/parakeet-unified-en-0.6b), int8 | turns speech into text | github.com/k2-fsa/sherpa-onnx | [NVIDIA Open Model License](https://www.nvidia.com/en-us/agreements/enterprise-software/nvidia-open-model-license/) |
| [Silero VAD](https://github.com/snakers4/silero-vad) | notices when someone speaks | github.com/k2-fsa/sherpa-onnx | MIT |
