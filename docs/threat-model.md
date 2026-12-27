# Password vault: threat model

This page says what Halcyon's password vault is designed to protect, what it isn't, and where to look if you'd like to review it. How the vault works day to day is in [features.md](features.md#password-vault).

The vault uses well-known parts, but it hasn't had a professional security audit. Reviewers are very welcome.

## What's being protected

- The saved passwords.
- The sites, usernames and notes saved with them, and the "never save" list.
- The master password.

Cookies, sign-ins, history and bookmarks aren't in the vault. They're kept in Halcyon's profile and database.

## How it's put together

- Everything is in one file, `vault.hcv`, encrypted with AES-256-GCM. The version from before the last save is kept next to it as `vault.hcv.bak`.
- The key comes from the master password through PBKDF2-SHA256, with 600,000 rounds and a random 16-byte salt.
- Every save uses a new random nonce. The file's header (version, rounds, salt and nonce) is authenticated along with the contents.
- The master password isn't stored anywhere, and there's no recovery key. If it's forgotten, the passwords are gone.
- The vault never leaves the PC unless you copy it, back it up or export it.

The code is in `src/Halcyon.Core/Vault.cs` (the file and its encryption) and `src/Halcyon.App/Services/VaultService.cs` (locking, saving and filling).

## What it's designed to protect against

| Threat | How |
|---|---|
| Someone gets a copy of the vault file or of a Halcyon backup | Without the master password, what's in the vault can't be read, site names included. The rest of a backup, such as history, bookmarks and settings, isn't encrypted. How long guessing takes depends on how strong the master password is. |
| Someone edits the vault file | The edit is detected when you unlock, and the vault doesn't open. An older copy put in its place isn't detected (see below). |
| A website asks for another site's login | A login belongs to one site: the same host (`www.` or not) and port. A login saved on `https` is never used on `http`. |
| A page inside a frame asks for a login | Only the page in the address bar can be filled. |
| A page tries to collect a login as soon as it opens | Halcyon fills by itself only after you click inside a sign-in field or tab into it, and not into fields that look hidden. |
| Someone on the network pretends to be a site on plain `http`, such as a router's address | Halcyon doesn't fill by itself there, only when you choose the login from the key button. Addresses on the PC itself, like `localhost`, are the exception. |
| A copied password stays behind in Windows | It's marked to stay out of the clipboard history and cloud sync, and cleared after 30 seconds or when Halcyon closes. |
| A website tries to use Halcyon's own pages to read the vault | Websites can't open, frame or send requests to `halcyon://` pages, and only the Passwords page can ask for passwords. |
| Someone at the computer uses Export or changes the master password | Both ask for the current master password again. While the vault is unlocked, passwords can still be shown (see below). |

## What it doesn't protect against

- **Malware on the PC.** A program running as you can record what you type, read Halcyon's memory while the vault is unlocked, or change Halcyon itself. No password manager can fully prevent that.
- **Someone using your PC while the vault is unlocked.** They can show, copy and fill passwords. The vault locks when Halcyon closes, and when you lock Windows or the PC goes to sleep, unless you turn that off. It locks after an idle time only if you choose one under Passwords → Options. The developer tools can't be opened on the Passwords page, but ones opened in the same tab before going there stay open.
- **A weak master password.** Anyone with a copy of the file can keep guessing for as long as they like. The minimum is 8 characters, but a long phrase you don't use anywhere else is much safer.
- **The site itself.** Once a login is filled in, that site can read it, and so can any script running on its page. Such a script can also disguise a sign-in field, for example under a picture that lets clicks through, so that one click fills it without you noticing. To rule that out, turn off filling by itself under Passwords → Options and use the key button.
- **Phishing you type into yourself.** Halcyon doesn't fill a login on a look-alike address, but it can't stop you from typing it there.
- **Exported files.** A CSV export isn't encrypted. Delete it as soon as you've used it.
- **The clipboard.** While a password is on it, other programs can read it.
- **Copies the web engine still has.** Passwords saved in Halcyon before it had a vault may also be in the web engine's own store, which the master password doesn't protect. Halcyon asks once whether to delete them, and a button on the Passwords page does the same.
- **Older copies.** A backup opens with the master password it had when it was made, even if you've changed it since.
- **Deleting or swapping the file.** If `vault.hcv` is missing, Halcyon brings it back from its copy, `vault.hcv.bak`. But someone who can write to your files can delete both, or put back an older vault. Halcyon can't tell that a copy is old. Keep a backup somewhere else.
- **What the file shows from outside.** Its size gives a rough idea of how much is saved, and its date shows when it last changed.
- **Memory.** Locking wipes the key, but copies of passwords can stay in memory for a while. A strong password Halcyon made for you is kept on purpose, in its tab, until you save or dismiss it, because it may be the only copy.

## What it relies on

- Windows, and your Windows account.
- The web engine (Microsoft Edge WebView2), which keeps websites apart from each other and from Halcyon's own pages.
- .NET's cryptography and random numbers.

## If you'd like to review it

Good places to start:

1. **The file:** encryption, saving, changing the master password, and what happens when something fails halfway (`Vault.cs`, `Backup.cs`).
2. **Filling:** which site gets which login, and when (`VaultService.cs`, `Vault.Matches`).
3. **Locking:** what's still reachable once the vault is locked (`VaultService.cs`, `Pages/passwords.html`).
4. **Halcyon's own pages:** what they can ask for, and how text from websites is shown in them (`Browser/PageBridge.cs`, `Pages/`).

`Halcyon.Core` doesn't need a window, so it can be tested on its own with `dotnet test`. Use made-up passwords in a separate profile (`HALCYON_DATA_DIR`, see [development.md](development.md)).

**Please report anything you find privately**, as described in [SECURITY.md](../SECURITY.md), not in a public issue.
