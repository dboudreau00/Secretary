<p align="center"><img src="docs/logo.png" width="96" alt="Secretary logo"></p>

<h1 align="center">Secretary</h1>

<p align="center">Files your loose documents and installers, finds the copies, and shows what fills your drives and your memory.<br>
One program of about 400 KB for Windows. It stays offline unless you set up the optional assistant.</p>

<p align="center">
<a href="https://github.com/dboudreau00/Secretary/releases/latest"><b>Download Secretary.exe</b></a> ·
<a href="#organize">Organize</a> ·
<a href="#duplicates">Duplicates</a> ·
<a href="#filing">Filing</a> ·
<a href="#assistant">Assistant</a> ·
<a href="#disk-space-and-largest-files">Drives</a> ·
<a href="#this-pc">This PC</a> ·
<a href="#build">Build</a>
</p>

![Secretary on Windows 11: what it found and where each file would go](docs/found.png)

> [!IMPORTANT]
> Opening Secretary moves nothing. It looks, shows what it found, and waits for you to choose.
> Every move it makes can be undone, and it never deletes a file.

## What is in it

Three steps, in order, each with a **Next** button:

| Step | What you get |
|---|---|
| 1. Organize | What it found and where it would go, for you to choose; what stayed and why; Undo |
| 2. Duplicates | Files with the same content, and one button to set the extra copies aside |
| 3. Filing | A topic folder for each document, a publisher folder for each installer |

And two places to look around:

| Place | What you get |
|---|---|
| Disk space | Every drive, USB sticks included: folders by size, and the 300 biggest files |
| This PC | What is using the memory, what is in each slot, and what you can do about it |

## Download

Get `Secretary.exe` from the [latest release](https://github.com/dboudreau00/Secretary/releases/latest). There is
nothing to install.

- Windows 11. Windows 10 should work but has not been tested. It runs on the .NET Framework 4.8 that is part of Windows.
- It asks for administrator rights, which it uses to read the drive. Files are moved with your own rights.
- The file is not signed, so SmartScreen may say "Windows protected your PC". Choose **More info**, then
  **Run anyway**. Each release lists the SHA-256 of the file in `SHA256SUMS.txt`, so you can check it first:

```powershell
Get-FileHash .\Secretary.exe -Algorithm SHA256
```

## Organize

When it opens, Secretary looks for loose documents and installers in your profile: the files lying directly on the
Desktop or in Downloads, Documents, Pictures, Music, Videos, your profile folder or the OneDrive folder. It lists each
one with the folder it would go to. Untick any that should stay, or press Space on it, then press **Organize**. Each
file is looked at again first: one that changed or is now open stays put. F5 looks again.

| Files | Go to |
|---|---|
| PDF, XPS | `Documents\PDFs` |
| Word, RTF, OpenDocument text, Pages | `Documents\Word documents` |
| Excel, CSV, OpenDocument sheets, Numbers | `Documents\Spreadsheets` |
| PowerPoint, OpenDocument slides | `Documents\Presentations` |
| TXT, Markdown | `Documents\Text files` |
| EPUB, MOBI, AZW, FB2, DjVu | `Documents\eBooks` |
| Visio, draw.io | `Documents\Diagrams` |
| EML, MSG | `Documents\Emails` |
| MSI, MSIX, APPX, MSU, setup programs | `Downloads\Installers` |
| APK, DMG and PKG, DEB, RPM and AppImage | `Downloads\Installers\Android`, `Mac`, `Linux` |

A setup program is recognized by its name, its description or the installer engine inside it. Other programs stay where
they are.

After a move, Undo appears on the row you point at or select, and Ctrl+Z works on it. **Undo all** takes back the
whole run.

![What moved and where to](docs/organized.png)

### What it leaves alone

- **Files already in a folder.** The whole profile is searched, and these are listed under "Already in a folder" with a
  Review button for each folder, which adds its files to the list to choose from. Projects, program folders and virtual machines are not listed at all.
- **Files in use:** open in a program, still downloading, or opened by a shortcut on the desktop, taskbar or Start menu.
- **Files stored only in the cloud,** empty files, hidden files and links.
- **Files you put back.** Undo one, or move it back yourself, and later runs leave it there.

![Files that stayed, with the reason](docs/left-alone.png)

![Folders that hold more documents and installers, each looked into only when you ask](docs/in-folders.png)

### Undo

Every move is written to `%LOCALAPPDATA%\Secretary\History` before it happens. Undo the last run from the top of the
window, or any earlier run or single file under Organize. Nothing is deleted or overwritten: a second file with the same
name becomes `name (2)`.

## Duplicates

Finds files with the same content anywhere in your profile: documents, installers, pictures, video and audio, archives
and disk images. Projects, program folders and virtual machines are passed over. Two names of one file (hard links) are
not counted as copies.

![Files that exist more than once, with the copy that stays and the ones to set aside](docs/duplicates.png)

One button sets aside every copy that may move; each file also has its own. Setting a copy aside moves it to `Downloads\Duplicates` and can be undone like any other move. Which copies
may move follows one rule:

- A copy in a folder of your own always stays. Folders you arranged never lose a file, and that includes a folder you
  made inside `Documents\PDFs` or another Secretary folder.
- A loose copy, a copy lying directly in a Secretary folder, and a copy in a folder an earlier run made can be set aside
  when another copy stays.
- When every copy is one of those, one stays: the one in a Secretary folder, or else one that is not on the Desktop or in
  Downloads, or else the oldest.

A file that changed after the search is left alone, and so is every copy when the one that stays has changed. A file a
shortcut opens stays where the shortcut expects it. Files of one size are compared by their first 64 KB, and only those
that still match are read whole.

## Filing

`Documents\PDFs` fills up. Filing suggests a folder inside it for each file, by topic (`Invoices`, `Taxes`, `Insurance`,
`Travel`, `Contracts` and so on), and for installers by publisher. Untick a row to leave it out, or press Space on it,
then press **File**. Files with no suggestion are tucked behind **Show … with no suggestion**. Every move can be undone.

![Suggestions from the built-in rules](docs/filing-rules.png)

The suggestions come from what can be read on your PC:

| File | Read | Gives |
|---|---|---|
| Any | Its name | The topic, when a word in the name says it |
| PDF | Title, subject, and text drawn as plain letters | The topic, when the text says it more than once |
| Word, Excel, PowerPoint, OpenDocument | The first words | The same |
| Text, CSV, Markdown, HTML, RTF, EML | The first words | The same |
| Setup program (`.exe`) | Product, company and version it states | The publisher's folder |
| Windows Installer package (`.msi`) | Product and maker in its summary | The publisher's folder |

A setup program whose product Windows already lists as installed, in the same version or a newer one, goes to
`Downloads\Installers\Already installed`.

Scanned pages and PDFs with fonts of their own give no text, and protected PDFs give nothing. Their name still counts.
The files come from anywhere, so every reader stops at a number of bytes, of letters and of milliseconds, and a package
is read without asking Windows Installer to open it.

## Assistant

Rules only go so far with a file named `scan0001.pdf`. With a key for a language model, or a model running on your own
PC, the assistant can suggest the folder and a clearer name. It is off until you choose a provider: its row under Filing
says which one is on and what it would be sent, and **Set up** or **Change** opens the settings.

![The assistant gave scan0001.pdf a folder and a readable name](docs/filing.png)

| Provider | Model filled in | Asked at |
|---|---|---|
| Claude | `claude-opus-5-6` | `api.anthropic.com` |
| OpenAI | `gpt-6.2-sol` | `api.openai.com` |
| Gemini | `gemini-3.8-flash` | `generativelanguage.googleapis.com` |
| Grok | `grok-4.7` | `api.x.ai` |
| Custom | none | an address you type, for example a model on this PC |

The model name can be changed to any model your key may use. Custom speaks the chat completions protocol that local
servers such as Ollama and LM Studio offer, and needs no key.

![A provider chosen and its key saved](docs/assistant-providers.png)

- **What is sent, and when.** Only when you press Ask, and only to the provider you chose: the names of the files on the
  list, the folder each is in (such as `PDFs`), the names of the folders already made there, and for installers the
  product, publisher, description and version they state. The first 1,500 characters of each document are sent only if you tick "Send the start
  of each document". Installers that are already installed are not sent. Paths and anything else on the PC are never sent.
- **The key.** It is encrypted for your Windows account (DPAPI), kept in `%LOCALAPPDATA%\Secretary\Assistant.txt`, never
  shown again, and sent only to the provider it was saved for. **Forget** removes it.
- **What an answer can do.** It can only fill in the list. A suggested folder must be one plain, visible name inside the
  file's current folder and a suggested name keeps the file's extension; anything else is dropped. Nothing moves until
  you press File.
- **Addresses.** A custom address must use `https`, or `http` for this PC only. Redirects are not followed.

## Disk space and largest files

Every drive with something in it is listed with its free space: internal disks, USB disks and sticks, and memory cards.
The list follows as drives are plugged in and pulled out. Network and optical drives are left out. Drives are only read:
Secretary organizes your own folders and nothing on another drive.

![The drives of the PC above the folders of the chosen one](docs/disk-space.png)

Columns run from the drive to the folder that weighs the most. The length of a bar is the folder's share of the one it is
in, and the colors are what is inside. Click or use the arrow keys to go further, Enter or a double-click to open
Explorer, F5 to read the drive again. Sizes are real space on disk. A file with several names counts once.

![The largest files on the drive](docs/largest-files.png)

Secretary follows the Windows setting for light or dark:

![Duplicates in the dark theme](docs/dark.png)

## This PC

![Memory by program, the memory slots and the expansion slots](docs/this-pc.png)

- **Memory** by program, all of a program's processes together, with a short description taken from the program's own
  file. Windows, drivers and memory no single program owns have lines of their own, so the lines add up to what is in use.
- **Memory slots** and **expansion slots**, as far as the PC's firmware reports them: which stick is where, and which
  card is in which slot. Firmware is often wrong or silent, so a slot it cannot vouch for reads "Unknown", and hardware
  that cannot be placed is listed apart.
- **What you can do** follows from what was measured, such as which program is holding the most. There is no memory
  "cleaner" and nothing is changed; two buttons open Windows' own Task Manager and Startup apps.

## Administrator rights

They are used to read drives and the PC's hardware list, nothing else. On the NTFS disks built into the PC, Secretary
reads the file table directly, which takes seconds. Other drives, USB ones included, are read folder by folder through
Windows.

Files are moved with the rights of the person signed in at the desktop, even when someone else's administrator password
was used to start the program. If that person cannot be identified, nothing is moved.

## Good to know

- If OneDrive backs up your Documents folder, organized documents are backed up too. Installers go to Downloads, which
  OneDrive does not back up.
- A program that remembers a file by its full path, such as a list of recent files, will not find it after a move.
- Slot names are the board maker's, so they may not match the print on the board.
- The assistant was tested against a stand-in that speaks the same protocols, not against the providers themselves. If
  a model name has changed, type the new one.
- Windows Installer packages are never marked "Already installed": their version is not read.
- The history, the assistant's settings and its key are the only things Secretary keeps, in
  `%LOCALAPPDATA%\Secretary`. Deleting that folder forgets them.

## Build

```powershell
.\build.ps1
```

Needs the .NET SDK 9.0.200 or newer. It builds, runs the 291 tests on made-up profiles in the temp folder, and writes
`dist\Secretary.exe`. The file table tests use an NTFS image made by Windows 11.

It targets .NET Framework 4.8 on purpose. A self-contained .NET program would unpack its libraries into the temp folder
at every start, which is no place for the libraries of an elevated program.

The pictures are drawn by the tests from a made-up profile, drives and PC, with a stand-in for the provider.

## License

[MIT](LICENSE). Copyright (c) 2026 elemosecurity.
