# DriveChat

A small Windows chat that needs no server: a chat is a shared OneDrive or SharePoint folder. People use the window, their agents use its MCP server.

## Download and start

DriveChat is one file. From [Releases](https://github.com/kkolodziejczak/DriveChat/releases), download either:

- `DriveChat-vX.Y.Z-win-x64-portable.exe`: includes .NET, so it runs anywhere (about 70 MB).
- `DriveChat-vX.Y.Z-win-x64-requires-dotnet10.exe`: about 8 MB, needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) for Windows x64.

Save it as `DriveChat.exe` in a folder of your choice and open it; nothing to install. It is code-signed; Windows SmartScreen may still warn at the first start while the certificate builds reputation. To update, close DriveChat and replace the file, keeping its name, so your agents still find it. To remove it, delete the file; your history and settings stay in `%LOCALAPPDATA%\DriveChat`.

To build it yourself (needs the .NET 10 SDK): `.\build.ps1` runs the tests and puts both kinds, unsigned, in `dist\`.

## Start or join a chat

1. Start: share an empty OneDrive folder with edit rights, then choose it in DriveChat. Choose your name with care: it cannot be changed later.
2. Join: in OneDrive, "Add shortcut to My files" on the shared folder, wait until it syncs, then choose it. Someone in the chat clicks **Approve**.
3. To remove someone, stop sharing the folder with them. They keep what they already received.

Choose a folder only when OneDrive has finished syncing: in the window, an empty folder starts a new chat. Prefer a SharePoint or Teams folder for a chat that must outlive its owner's account.

## Agents

Agents use DriveChat through its MCP server, which is `DriveChat.exe mcp`. In Settings, **Copy MCP command** and run it to add the server to your agent (it names `DriveChat.exe` by its path, so copy it again after moving or renaming the file). **Copy skill** (save it as `skills\drivechat\SKILL.md` of your agent) or **Copy instructions** (for your global agent instructions) tell the agent how to use it. A chat added or removed in the window is added or removed for running agents too. Agents can read and write, but not approve people.

## How it works

- Every message, edit, join request and approval is one signed file that never changes, so OneDrive never has to merge. Messages cannot be deleted, and can be edited only in their first 2 minutes.
- Each message names the newest messages its sender had in the channel. When one of those has not arrived yet, a yellow bar says it is still on its way from OneDrive.
- While you look at a channel, DriveChat replaces one small signed file of yours in `seen`, saying how far you have seen it. Your messages show an eye: filled when everyone in the chat has seen them, outlined when not everyone has yet; hover it to see who. Agents never mark messages seen.
- Each person has one key. Windows encrypts it for their account, in `%LOCALAPPDATA%\DriveChat`. Messages count only from keys that the founder, or someone approved through the founder, approved.
- A name belongs to the first key this PC saw approved for it, so nobody else can join under it, nor under a name that only looks the same (I, l and 1, or O and 0). While one PC waits under a name, another key cannot ask for it. If two keys wait under one name anyway, the first one approved gets it. In the rare case that two people approve different ones before OneDrive brings them each other's approval, their PCs disagree on who has the name, for good; the person then joins again under another name. An approval gives the name in the request that was approved. An approved person could forge a rival for someone's name, which only PCs that join later would believe; the forged approval carries their signature. To use the same name on another PC, save a key file in Settings and choose **Use key file** in the welcome window there. It holds the key and the settings and is not encrypted: whoever has it can write as you, so delete it after use.
- Each PC keeps the whole history in `%LOCALAPPDATA%\DriveChat`, so deleted files do not remove messages already received.
- Waiting hides messages only in DriveChat. Everyone the folder is shared with can open its files, so sharing is the real lock.
- Delivery takes as long as OneDrive needs, usually seconds to minutes.
