// Example ZenithLauncher Plugin (Stage 1 JS / Jint)
// Install via: Settings -> Plugins (Beta) -> Install from file

export const manifest = {
    id: "auto-world-backup",
    name: "Auto World Backup",
    version: "1.0.0",
    author: "Zenith Community",
    description: "Creates a snapshot of profile worlds (saves/) before launch or from the profile context menu.",
    permissions: ["fs.instances"]
};

export const settings = [
    {
        key: "backupOnLaunch",
        type: "bool",
        title: "Backup worlds before launch",
        description: "Automatically archive the saves/ folder whenever a profile starts.",
        defaultValue: true
    },
    {
        key: "format",
        type: "select",
        title: "Archive format",
        options: ["zip", "folder"],
        defaultValue: "zip"
    },
    {
        key: "folderName",
        type: "string",
        title: "Backup subdirectory",
        description: "Subfolder inside plugin data directory where backups are saved.",
        defaultValue: "world-backups"
    },
    {
        key: "backupNow",
        type: "button",
        title: "Manual backup",
        description: "Back up worlds for the currently selected profile right now.",
        buttonText: "Backup Selected"
    }
];

function formatTimestamp() {
    const now = new Date();
    const pad = (n) => String(n).padStart(2, "0");
    return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}_${pad(now.getHours())}-${pad(now.getMinutes())}-${pad(now.getSeconds())}`;
}

export function register(api) {
    function backupProfileWorlds(instance) {
        if (!instance || !instance.path) {
            api.ui.showToast("No valid profile path to back up.");
            return false;
        }

        const savesDir = api.fs.join(instance.path, "saves");
        if (!api.fs.dirExists(savesDir)) {
            api.log.info(`Skipping backup for '${instance.name}': saves folder not found.`);
            return false;
        }

        const savesEntries = api.fs.listDir(savesDir);
        if (!savesEntries || savesEntries.length === 0) {
            api.log.info(`Skipping backup for '${instance.name}': saves folder is empty.`);
            return false;
        }

        const subdir = String(api.config.get("folderName", "world-backups") || "world-backups").trim();
        const mode = String(api.config.get("format", "zip"));
        const safeProfile = String(instance.id || instance.name || "profile");
        const targetBase = api.fs.join(api.fs.dataDir(), subdir, safeProfile);
        api.fs.createDir(targetBase);

        const stamp = formatTimestamp();
        if (mode === "folder") {
            const destDir = api.fs.join(targetBase, stamp);
            api.fs.copyDir(savesDir, destDir, true);
            api.log.info(`Copied saves for '${instance.name}' to '${destDir}'.`);
        } else {
            const destZip = api.fs.join(targetBase, `saves-${stamp}.zip`);
            api.fs.zipDir(savesDir, destZip);
            api.log.info(`Archived saves for '${instance.name}' to '${destZip}'.`);
        }

        api.ui.showToast(`Backed up worlds for ${instance.name}`);
        return true;
    }

    api.onBeforeGameLaunch((ctx) => {
        if (!api.config.get("backupOnLaunch", true))
            return;

        backupProfileWorlds(ctx.instance);
    });

    api.onSettingButton("backupNow", () => {
        const selected = api.profiles.getSelected();
        if (!selected) {
            api.ui.showToast("Select a profile first.");
            return;
        }
        if (!backupProfileWorlds(selected)) {
            api.ui.showToast(`No worlds found in ${selected.name}.`);
        }
    });

    api.registerProfileAction({
        id: "backup-worlds-now",
        title: "Backup Worlds Now",
        run: (instance) => {
            if (!backupProfileWorlds(instance)) {
                api.ui.showToast(`No worlds found in ${instance.name}.`);
            }
        }
    });
}
