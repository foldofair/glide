# Security

Glide moves the mouse and types, so a mistake in it can do real harm. Please report a security problem privately: on GitHub, open the **Security** tab and press **Report a vulnerability**. Do not open a public issue for it.

Especially interesting:

- text on a page, in a mail or in a file name that makes Glide do something the user did not ask for
- a way past the rules in `src/Core/SafetyPolicy.cs`, or into a password box
- another program on the same PC that can give Glide orders, or listen in on its connection to Claude Code
- words, pictures or sign-in data that end up in the log or anywhere else on the disk

Only the latest release gets fixes.
