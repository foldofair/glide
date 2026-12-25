# How Glide looks and moves

The rules behind the windows and the blue shape. The values live in the code; this says why they are what they are.

## One amount of paint

Glide is a body of soft blue paint that lies at the bottom of the screen, right above the taskbar. Starting it brings up this body and nothing else, and it already listens. There is no window to get past. At rest it is held in one small, dense dot right at the edge, without haze, that does not move at all. When it opens, the same paint spreads upwards and gets lighter. During a task a part of it leaves, goes along with the pointer and says what is going on, and a drop runs ahead to mark the target. At the end everything flows back, and the body at the bottom opens with the result. The window only comes when it is asked for. It is made of the same paint: every task lies in it like a sheet that was covered while someone was spraying.

Each colour means one thing.

| Paint | Means | Paint, light, dense | Writing |
|---|---|---|---|
| Bluebell | rests, listens, works, is done | #a1c8fa #acdcfc #4880cf | #0f284d, quiet #314d72 |
| Peach | a question to you | #ffc6a9 #fed9bf #cc6345 | #3e1d14, quiet #723e2e |
| Plum | something went wrong | #7d3056 #964567 #622344 | #fef4f8, quiet #f5d8e4 |

Colour never says it alone. A question is larger and names its answers, and a fault says what is in the way and then what to do.

## Finish

A firm, even core for the writing, fine grain in it, and the same paint in loose flecks around the edge. No glow, no glass, no dark outline. Writing never stands on the haze. When Glide is paused, the haze is drawn in and nothing moves.

## Shape and type

- Corners: body 22, sheet 14, button 11, outline around a target 9, row 6.
- Segoe UI Variable, which Windows brings along. Live words 21/28, a question or result 17/24 semibold, everything else 15/21. In the window the latest result is the largest type there is.
- Everything written in the window starts at the same left edge, 30 units in.
- One filled button in the whole window: Speak, or Start as soon as there is something typed.

## Movement

Springs, so that everything can turn round in the middle. Response in seconds, then damping.

| What | Values |
|---|---|
| Position | .34, 1 |
| Width / height | .28, .88 / .28, .93 |
| Following the pointer | .42, 1 |
| The drop | .20, 1 |
| Outline / opening, colour | .20, 1 / .16, 1 |
| Voice, up / down | .024 s / .072 s, at most 20 units |
| Microphone stands up / head turns / turns back | .26 s / .15 s / .10 s |

The lower edge of the body never moves, so the signs stay where they are while it grows. The voice is one soft swell that travels along the upper edge. If the user has Glide at the top of the screen, everything is the other way round. The swell never becomes a drop there, because that would look as if the paint was running.

Glide's actions never wait for a movement, and stopping and pausing take effect at once. If animations are switched off in Windows, every state appears finished.

## Words

A verb and its object: "Opening the reply". Never "done" before it was checked. A setting is a sentence, and the words that can be changed are the ones to press.

## The small microphone and the icon

The microphone is the only object with depth. Its head turns to the pointer while the stand stays put, and it stands up when Glide is called. It is filled as long as the microphone is open. The icon is the body with Glide's movement cut through it: a curve that leaves slowly, hurries in the middle and arrives slowly. Both are made from the files in `art`.

## High contrast

The colours of Windows, solid areas, real outlines, no paint.