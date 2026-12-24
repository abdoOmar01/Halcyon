# Security policy

Halcyon is a web browser with its own password vault, so security reports are very welcome.

What the vault is designed to protect, and what it isn't, is in the [threat model](docs/threat-model.md).

## Reporting a vulnerability

Please **don't open a public issue** for a security problem. Report it privately instead:

1. Go to the repository's **Security** tab.
2. Choose **Report a vulnerability** (GitHub's private vulnerability reporting).
3. Describe the problem, the Halcyon version, and the steps to reproduce it.

Only you and the maintainer can see the report. You'll get a reply as soon as possible. Once a fix has been released, the advisory can be published, with credit to you if you'd like.

Things that are especially worth reporting:

- anything that reads or decrypts the password vault (`vault.hcv`) without the master password, or leaks logins to the wrong site
- a website reaching Halcyon's internal pages (`halcyon://…`) or calling their host bridge
- ways around HTTPS-only mode, the download safety prompt, or private windows keeping data
- a backup or import file that makes Halcyon write outside its own data folder

## Supported versions

Only the [latest release](../../releases/latest) gets security fixes. Please check that a problem still happens there before reporting it.

The page engine is Microsoft Edge WebView2, which Windows updates by itself. Please report bugs in the engine (Chromium) to Microsoft or the Chromium project, not here.
