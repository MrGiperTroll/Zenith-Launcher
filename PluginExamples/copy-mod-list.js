// Example ZenithLauncher Plugin (Stage 1 JS / Jint)
// Install via: Settings -> Plugins (Beta) -> Install from file

export const manifest = {
    id: "copy-mod-list",
    name: "Copy Mod List",
    version: "1.1.0",
    author: "Zenith Community",
    description: "Adds a profile context menu action and a Mods toolbar button to copy the profile's mod list.",
    permissions: ["fs.instances"]
};

export const settings = [
    {
        key: "format",
        type: "select",
        title: "Output format",
        options: ["markdown", "plain"],
        defaultValue: "markdown"
    },
    {
        key: "includeDisabled",
        type: "bool",
        title: "Include disabled mods",
        description: "Include files ending with .jar.disabled in the copied list.",
        defaultValue: false
    }
];

export function register(api) {
    function copyModsForInstance(instance) {
        if (!instance || !instance.path) {
            api.ui.showToast("Profile path is empty.");
            return;
        }

        const modsDir = api.fs.join(instance.path, "mods");
        if (!api.fs.dirExists(modsDir)) {
            api.ui.showToast(`No mods folder in ${instance.name}.`);
            return;
        }

        const includeDisabled = Boolean(api.config.get("includeDisabled", false));
        const format = String(api.config.get("format", "markdown"));
        const files = api.fs.listDir(modsDir).filter((name) => {
            const lower = String(name).toLowerCase();
            if (lower.endsWith(".jar")) return true;
            if (includeDisabled && lower.endsWith(".jar.disabled")) return true;
            return false;
        });

        if (files.length === 0) {
            api.ui.showToast(`No mods found in ${instance.name}.`);
            return;
        }

        let text;
        if (format === "plain") {
            text = `${instance.name} (${instance.version} ${instance.loaderType})\n` + files.join("\n");
        } else {
            const lines = files.map((f) => `- \`${f}\``);
            text = `## ${instance.name} (${instance.version} ${instance.loaderType})\n${lines.join("\n")}`;
        }

        api.ui.copyText(text);
        api.log.info(`Copied ${files.length} mod(s) from '${instance.name}'.`);
        api.ui.showToast(`Copied ${files.length} mod(s) to clipboard`);
    }

    api.registerProfileAction({
        id: "copy-mod-list-action",
        title: "Copy Mod List",
        run: copyModsForInstance
    });

    api.ui.addInstanceAction({
        id: "copy-mod-list-mods-btn",
        title: "Copy Mod List",
        placement: "modsToolbar",
        run: copyModsForInstance
    });
}
