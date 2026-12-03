# DriveChat

A small Windows chat that needs no server: a chat is a shared OneDrive or SharePoint folder. People use the window, their agents use the `drivechat` command or MCP server.

## Build and start

```powershell
.\build.ps1                 # tests, then dist\ with both programs (needs the .NET 10 SDK)
dist\DriveChat.exe          # the chat window; nothing to install
```

Zip `dist` for colleagues; they need nothing else. The programs are not code-signed, so Windows may warn at the first start. To update, close DriveChat and replace the folder. To remove it, delete the folder; your history and settings stay in `%LOCALAPPDATA%\DriveChat`.

## Start or join a chat

1. Start: share an empty OneDrive folder with edit rights, then choose it in DriveChat.
2. Join: in OneDrive, "Add shortcut to My files" on the shared folder, wait until it syncs, then choose it. Someone in the chat clicks **Approve**.
3. To remove someone, stop sharing the folder with them. They keep what they already received.

Choose a folder only when OneDrive has finished syncing: in the window, an empty folder starts a new chat. Prefer a SharePoint or Teams folder for a chat that must outlive its owner's account.

## Agents

Put the `Cli` folder on your PATH, copy [skill/drivechat](skill/drivechat) to `~\.claude\skills` or `~\.codex\skills`, and append [skill/AGENTS-snippet.md](skill/AGENTS-snippet.md) to your global agent instructions. To use MCP instead of commands: `claude mcp add drivechat -- drivechat mcp`. Restart the agent after adding a chat. Agents can read and write, but not approve people.

## How it works

- Every message, edit, deletion, join request and approval is one signed file that never changes, so OneDrive never has to merge.
- Each PC has one key, in its security chip where there is one. Messages count only from keys that the founder, or someone approved through the founder, approved.
- A name belongs to the first key this PC saw approved for it, so nobody else can join under it. An approved person could forge a rival for someone's name, which only PCs that join later would believe; the forged approval carries their signature. A second PC has its own key and needs its own name.
- Each PC keeps the whole history in `%LOCALAPPDATA%\DriveChat`, so deleted files do not remove messages already received.
- Waiting hides messages only in DriveChat. Everyone the folder is shared with can open its files, so sharing is the real lock.
- Delivery takes as long as OneDrive needs, usually seconds to minutes.
