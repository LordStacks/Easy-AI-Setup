# Changes

## 1.0 (19 December 2026)
The first release. Versions 4.0 to 4.9 below were test versions.

**Models**
- Top 5 models for five jobs on the Home page: cyber security, coding, general purpose, hacking, and data analysis and system coordination. Each list names where its order comes from.
- The five most downloaded obliterated models, clearly marked, with their own list and filter.
- The list of models updates itself when the app is opened and with Check for updates. New models are marked for two weeks, and popular new obliterated models appear by themselves.
- Models that come in several files on Hugging Face can be installed, checked and updated. The app downloads and checks the files, and Ollama puts them together.
- Real download sizes for the models in the top lists.
- Added: muse-glimmer-1.5, molmoweb2, clef-2, nemotron-3.5-decision, embeddinggemma-biomed, d3.1-nano and Foundation-Sec 8B Reasoning.

**Apps**
- Added: OpenHands, Agent Zero, goose, goose CLI, Lemonade Server, SearXNG and Qdrant.
- New group, Speed and tools: llmfit, CrystalDiskMark, CrystalDiskInfo, HWiNFO, GPU-Z, MSI Afterburner, NVCleanstall, WizTree, RAMMap, Process Lasso and Tailscale.

**Speed, on the System page**
- Load models faster: models stay ready for 30 minutes and are read from the drive in bigger steps. Can be switched off again.
- Measure how fast the drive with your models reads.
- Refresh M.2 drives and other SSDs (TRIM).

## 4.9 (19 December 2026)
- Installed models that are not in the Ollama library, such as ones from Hugging Face, are listed at the top of the Models page. "Runs well here" also lists every model you already have.
- The Hugging Face model in Author's Favs is no longer part of the built-in list. Added by hand, it shows like any other model of yours.
- The model folder shows one entry per model with its real name and size.

## 4.8 (19 December 2026)
- The switch for starting at sign-in shows the right state as soon as the app opens, and changes at once, also while downloads are running.
- A new version of the app no longer asks to replace the sign-in copy, unless the part that runs at sign-in has changed.
- Version numbers and lists in My AI change as soon as each update is finished, not after the whole list.
- Server apps show their version number, if their maker publishes it.
- n8n can be checked for updates again. If its own site refuses, Docker Hub is asked.

## 4.7 (19 December 2026)
Everything since the version of 15 December.

**Finding what is installed**
- Models are found even when Ollama is not running or Ubuntu's disk is full.
- The app says so when a check failed, instead of "nothing installed".
- The version number is shown next to the name.

**Models**
- Remove a model on the Models page, next to its size. New Installed filter.
- Link to the model folder. It opens read-only.
- If a model needs a newer Ollama, the app asks, updates Ollama and then downloads the model.
- Update checks read the file lists of models that come in several formats.

**Cleaning up by itself**
- Files of an older version go after a model is updated.
- A download that is stopped, or does not fit, is removed right away.
- After a lost connection the downloaded part is kept for a day, so trying again carries on.
- Older leftovers go when the app opens.

**Disk space**
- Downloads are compared with Ubuntu's own disk, not the Windows drive, with an Add space button that fills in the amount.
- A model that turns out not to fit is stopped before it fills the disk.
- Add space to Ubuntu's disk. A full disk and a damaged disk are told apart, and a damaged one can be repaired. Backup of app data first.

**System page**
- Processor, memory, every graphics card, loaded models, server apps, Ubuntu's disk and all drives, every 30 seconds while the page is open.
- Graphics cards that are offline, with a driver warning, a link to the maker's driver page and a Restart cards button.
- Never sleep, and the Windows power plan.

**Starting and staying on**
- Docker is started when you check for updates or update, and when the app opens if starting at sign-in is on.
- Warns when starting at sign-in is switched off in Windows or uses an older copy.
- Optional system tray icon with a quick readout when you point at it.

**Other**
- Example in the domain section. A pasted address is cleaned up.
- The list on the left always fits the window.
