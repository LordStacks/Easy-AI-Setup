# AI Installer

A Windows app that installs AI for you. Tick what you want, press Install, and it handles the setup.

![Choosing apps](docs/apps.png)

## What it installs

- **111 apps:** assistants such as Claude, ChatGPT and Gemini, code editors, command-line coding agents, image and voice tools, hardware and drive tools, and self-hosted web apps such as Open WebUI, n8n and Dify.
- **290 models** from the Ollama library and Hugging Face, with the sizes that fit your graphics cards marked. The list updates itself each time you open the app, and new models are marked.
- **Top 5 models for each job** on the Home page: cyber security, coding, general purpose, hacking, and data analysis and system coordination. Each list names the source of its order.
- **Anything else** in the Windows package catalog, or any Ollama or Hugging Face GGUF model by name.

**Obliterated models** are models whose refusals were removed by the person who uploaded them, also known as abliterated or uncensored. They are clearly marked. They will not warn you or say no, so check what they tell you, and use them and the hacking list only for things you are allowed to do, such as testing your own systems. They are community uploads that AI Installer does not check.

Gold, silver and bronze stars mark the three most popular picks in each list. Choosing one as a quick pick also selects what it needs, such as Ollama and a model for n8n.

You can install everything at once, see live progress, and later open, stop or remove what you installed, and update what is out of date. The app looks for updates once when you open it, or when you press Check for updates under My AI. An Update button appears only next to something that has a newer version. After a model is updated, files left over from its older version are deleted. If older leftovers or unfinished downloads are found, My AI shows how much space they use and a Clean up button.

The System page shows processor, memory, graphics card and drive use, what your models and server apps are using, and how full Ubuntu's disk is. It can also make that disk bigger (needs WSL 2.5 or newer), keep the PC from going to sleep, switch the power plan, load models faster, measure how fast your model drive reads, and refresh your SSDs (TRIM). It reads every 30 seconds, only while the page is open. Under Sharing and startup you can let the app stay in the system tray after its window is closed. Point at the icon for a quick readout.

![Choosing models](docs/models.png)

## Get started

You need Windows 10 or 11 with winget and Microsoft Edge, which are normally already there.

1. Download [`AI Installer.exe`](https://raw.githubusercontent.com/LordStacks/Easy-AI-Setup/main/AI%20Installer.exe).
2. Open it. The app is not signed, so Windows may warn you about an unknown publisher.
3. Tick what you want and press Install.

Server apps and models run in Ubuntu on Windows (WSL 2). The app adds it when needed, which takes administrator permission and sometimes a restart.

**MLX models:** some models only come in MLX format. On PCs with an NVIDIA card, the app adds Ollama's MLX package by itself (about 1.1 GB) and adds it again after each Ollama update. It needs an NVIDIA driver that supports CUDA 13.

**Graphics cards:** all NVIDIA cards in the PC are counted together. On a PC with AMD or Intel Arc cards and no NVIDIA card, the app uses Ollama for Windows instead, which supports them. That path is new and lightly tested.

**Large models:** by default Windows gives Ubuntu half of your memory. To raise that, create `C:\Users\<you>\.wslconfig` containing:

```ini
[wsl2]
memory=80GB
```

Use a number that suits your PC, then restart.

## Good to know

- This is an early release. It has had little real-world testing, so please open an issue if something fails, and include the log from `%LOCALAPPDATA%\AI Installer\install.log`. Read it first and remove anything private, such as your Windows username in folder paths.
- Before installing, the app links to the terms of what you picked and asks you to accept them. Many apps need an account with their maker.
- Nothing is shared on your network unless you turn it on, and then only on your home network.
- Ollama has no password, so only share it on a network you trust.
- Some model sizes are estimates.
- Models that come in several files on Hugging Face work only with Ollama in Ubuntu, and with text only.

## Your details

- AI Installer has no account, no tracking and no ads. It asks only for the passwords of the self-hosted apps that need one, and an optional web address. To keep its lists current it asks ollama.com, huggingface.co and the makers' download sites what is new, when you open it or press Check for updates.
- Both are forgotten when it closes, unless you tick the box to save them. Saved details are encrypted with Windows data protection (DPAPI) for your Windows account.
- **Not encrypted:** Odysseus, Langflow, Khoj and Open Notebook each keep their own password in a settings file inside Ubuntu, because they need it to run. Anyone with administrator access to the PC can read it, so use a password you don't use elsewhere.

## Third-party software

- This repo contains no third-party apps or models. AI Installer downloads each one from its maker or from the registry where it is published: winget, npm, PyPI, Docker registries, GitHub, Ollama or Hugging Face.
- Some items are community-made, not made by the company whose technology they use. Kokoro TTS, the Whisper server and many models are examples.
- Every item has its own license. Some limit business use, including n8n, Dify and several models. Check the license before using one at work.
- AI Installer is independent. Listing an app does not mean its maker endorses this project.
- **Are you a maker?** To correct or remove your entry, open an issue and it will be handled promptly.
- **Antivirus:** the app is unsigned and installs other software, so a scanner may flag it. You can read the source and build it yourself with `source/build.cmd`.

## How it works

One small C# program with no dependencies beyond the .NET Framework built into Windows. It serves its own page on `127.0.0.1` and shows it in an Edge window. Desktop apps come from winget, command-line tools from winget, npm and uv, and server apps run in Docker inside Ubuntu.

| Path | What it is |
| --- | --- |
| `source/Program.cs` | The installer |
| `source/catalog.json` | The list of apps and models |
| `source/scripts/` | The steps that run inside Ubuntu |
| `source/ui/index.html` | The window |
| `source/build.cmd` | Rebuilds the `.exe` with the compiler that ships with Windows |

To add an app, edit `source/catalog.json` and run `source/build.cmd`.

## Credits

Not affiliated with any of the apps or companies listed. Names belong to their owners. The interface uses Bricolage Grotesque and Hanken Grotesk, under the [SIL Open Font License](docs/font-licenses).

## License

[MIT](LICENSE)
