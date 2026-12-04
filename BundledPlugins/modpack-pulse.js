export const manifest = {
  id: "modpack-pulse",
  name: "Modpack Pulse",
  version: "1.0.0",
  author: "Zenith Team",
  description: "Save modlist snapshots, inspect changes between sessions, and export clean formatted modlists.",
  permissions: ["fs.instances"]
};

export const settings = [
  {
    key: "includeDisabledInExport",
    type: "bool",
    title: "Include disabled mods in export",
    description: "Append .disabled mods to copied lists.",
    default: false
  }
];

const I18N = {
  en: {
    nav_title: "Modpack Pulse",
    tab_title: "Mod Diff",
    action_copy: "Copy Modlist",
    subtitle: "Compare current mods against a saved baseline snapshot or share your list.",
    empty_profile: "Select a profile to track modpack changes.",
    btn_save_snap: "Save snapshot",
    btn_copy_list: "Copy modlist",
    badge_mods: "{0} active / {1} total",
    badge_diff: "Added: {0} · Removed: {1} · Updated: {2} · State: {3}",
    no_snap_yet: "No baseline snapshot saved for this profile yet. Click «Save snapshot» to start tracking changes.",
    no_diff: "Current mods match your saved baseline snapshot ({0}).",
    card_diff: "Changes Since Snapshot ({0})",
    card_current: "Installed Mods ({0})",
    kind_added: "+ Added",
    kind_removed: "- Removed",
    kind_updated: "~ Updated",
    kind_state: "Toggled",
    state_enabled: "Enabled",
    state_disabled: "Disabled",
    toast_saved: "Saved modlist snapshot ({0} mods).",
    toast_copied: "Copied {0} mod entries to clipboard."
  },
  ru: {
    nav_title: "Снимки модов",
    tab_title: "Изменения модов",
    action_copy: "Копировать список модов",
    subtitle: "Сравнение текущего набора модов с базовым снимком и экспорт списка для друзей.",
    empty_profile: "Выберите профиль для отслеживания изменений модпака.",
    btn_save_snap: "Сохранить снимок",
    btn_copy_list: "Копировать список",
    badge_mods: "{0} вкл. / {1} всего",
    badge_diff: "Новые: {0} · Удалены: {1} · Обновлены: {2} · Статус: {3}",
    no_snap_yet: "Для этого профиля ещё нет базового снимка. Нажмите «Сохранить снимок» для фиксации состава модов.",
    no_diff: "Состав модов полностью совпадает со снимком от {0}.",
    card_diff: "Изменения относительно снимка ({0})",
    card_current: "Установленные моды ({0})",
    kind_added: "+ Добавлен",
    kind_removed: "- Удалён",
    kind_updated: "~ Обновлён",
    kind_state: "Переключён",
    state_enabled: "Включён",
    state_disabled: "Отключён",
    toast_saved: "Снимок состава сохранён ({0} модов).",
    toast_copied: "Скопировано позиций: {0}."
  },
  uk: {
    nav_title: "Знімки модів",
    tab_title: "Зміни модів",
    action_copy: "Копіювати список модів",
    subtitle: "Порівняння поточного набору модів із базовим знімком та експорт списку.",
    empty_profile: "Виберіть профіль для відстеження змін збірки.",
    btn_save_snap: "Зберегти знімок",
    btn_copy_list: "Копіювати список",
    badge_mods: "{0} увімкн. / {1} всього",
    badge_diff: "Додано: {0} · Видалено: {1} · Оновлено: {2} · Стан: {3}",
    no_snap_yet: "Базового знімка ще немає. Натисніть «Зберегти знімок», щоб зафіксувати список модів.",
    no_diff: "Склад модів повністю збігається зі знімком ({0}).",
    card_diff: "Зміни від знімка ({0})",
    card_current: "Встановлені моди ({0})",
    kind_added: "+ Додано",
    kind_removed: "- Видалено",
    kind_updated: "~ Оновлено",
    kind_state: "Перемкнено",
    state_enabled: "Увімкнено",
    state_disabled: "Вимкнено",
    toast_saved: "Знімок збережено ({0} модів).",
    toast_copied: "Скопійовано модів: {0}."
  },
  de: {
    nav_title: "Modpack-Vergleich",
    tab_title: "Mod-Diff",
    action_copy: "Modliste kopieren",
    subtitle: "Vergleicht installierte Mods mit einem Snapshot und kopiert formatierte Listen.",
    empty_profile: "Wähle ein Profil aus, um Mod-Änderungen zu verfolgen.",
    btn_save_snap: "Snapshot speichern",
    btn_copy_list: "Modliste kopieren",
    badge_mods: "{0} aktiv / {1} gesamt",
    badge_diff: "Neu: {0} · Entfernt: {1} · Aktualisiert: {2} · Status: {3}",
    no_snap_yet: "Noch kein Basis-Snapshot für dieses Profil vorhanden.",
    no_diff: "Die Modliste entspricht vollständig dem Snapshot ({0}).",
    card_diff: "Änderungen seit Snapshot ({0})",
    card_current: "Installierte Mods ({0})",
    kind_added: "+ Hinzugefügt",
    kind_removed: "- Entfernt",
    kind_updated: "~ Aktualisiert",
    kind_state: "Geändert",
    state_enabled: "Aktiv",
    state_disabled: "Deaktiviert",
    toast_saved: "Snapshot gespeichert ({0} Mods).",
    toast_copied: "{0} Mods in Zwischenablage kopiert."
  },
  fr: {
    nav_title: "Suivi Modpack",
    tab_title: "Diff Mods",
    action_copy: "Copier la liste",
    subtitle: "Comparez les mods installés avec un instantané et partagez la liste.",
    empty_profile: "Sélectionnez un profil pour suivre les changements.",
    btn_save_snap: "Enregistrer l'instantané",
    btn_copy_list: "Copier la liste",
    badge_mods: "{0} actifs / {1} total",
    badge_diff: "Ajoutés : {0} · Retirés : {1} · MàJ : {2} · État : {3}",
    no_snap_yet: "Aucun instantané enregistré pour ce profil.",
    no_diff: "Les mods correspondent à l'instantané du {0}.",
    card_diff: "Changements depuis ({0})",
    card_current: "Mods installés ({0})",
    kind_added: "+ Ajouté",
    kind_removed: "- Retiré",
    kind_updated: "~ Mis à jour",
    kind_state: "Basculé",
    state_enabled: "Activé",
    state_disabled: "Désactivé",
    toast_saved: "Instantané enregistré ({0} mods).",
    toast_copied: "{0} mods copiés dans le presse-papiers."
  },
  tr: {
    nav_title: "Mod Paketi Takibi",
    tab_title: "Mod Farkları",
    action_copy: "Mod Listesini Kopyala",
    subtitle: "Mevcut modları kayıtlı anlık görüntü ile karşılaştırın ve paylaşın.",
    empty_profile: "Mod değişimlerini görmek için bir profil seçin.",
    btn_save_snap: "Anlık görüntü kaydet",
    btn_copy_list: "Listeyi kopyala",
    badge_mods: "{0} etkin / {1} toplam",
    badge_diff: "Eklenen: {0} · Silinen: {1} · Güncel: {2} · Durum: {3}",
    no_snap_yet: "Bu profil için henüz temel anlık görüntü kaydedilmedi.",
    no_diff: "Mevcut modlar kayıtlı anlık görüntü ile aynı ({0}).",
    card_diff: "Anlık Görüntüden Değişiklikler ({0})",
    card_current: "Yüklü Modlar ({0})",
    kind_added: "+ Eklendi",
    kind_removed: "- Kaldırıldı",
    kind_updated: "~ Güncellendi",
    kind_state: "Değişti",
    state_enabled: "Etkin",
    state_disabled: "Devre dışı",
    toast_saved: "Anlık görüntü kaydedildi ({0} mod).",
    toast_copied: "{0} mod panoya kopyalandı."
  }
};

export function register(api) {
  let lang = normalizeLang(api.launcher.getLanguage ? api.launcher.getLanguage() : "en");
  let sidebarHandle = null;
  const tabHandles = {};

  function normalizeLang(code) {
    const clean = String(code || "en").trim().toLowerCase().split(/[-_]/)[0];
    return I18N[clean] ? clean : "en";
  }

  function t(key) {
    const dict = I18N[lang] || I18N.en;
    let str = dict[key] !== undefined ? dict[key] : (I18N.en[key] !== undefined ? I18N.en[key] : key);
    for (let i = 1; i < arguments.length; i++) {
      str = str.replace(new RegExp("\\{" + (i - 1) + "\\}", "g"), String(arguments[i] == null ? "" : arguments[i]));
    }
    return str;
  }

  function snapFile(instanceId) {
    return api.fs.join(api.fs.dataDir(), "snap-" + instanceId + ".json");
  }

  function readBaseline(instanceId) {
    try {
      const p = snapFile(instanceId);
      if (!api.fs.exists(p)) return null;
      return JSON.parse(api.fs.readText(p));
    } catch (e) {
      return null;
    }
  }

  function saveBaseline(inst) {
    const mods = api.instances.getMods(inst.id) || [];
    const payload = {
      savedAt: new Date().toLocaleString(),
      mods: mods.map(m => ({ id: m.id, name: m.name, version: m.version, fileName: m.fileName, isEnabled: m.isEnabled }))
    };
    api.fs.writeText(snapFile(inst.id), JSON.stringify(payload, null, 2));
    api.ui.showToast(t("toast_saved", mods.length));
    redraw();
  }

  function copyModlist(inst) {
    const includeDisabled = api.config.get("includeDisabledInExport", false);
    const mods = (api.instances.getMods(inst.id) || []).filter(m => includeDisabled || m.isEnabled);
    const lines = [inst.name + " (" + inst.version + " " + inst.loaderType + ")"];
    mods.forEach(m => {
      const tag = m.isEnabled ? "" : " [" + t("state_disabled") + "]";
      lines.push("- " + m.name + (m.id ? " (" + m.id + ")" : "") + (m.version ? " v" + m.version : "") + tag);
    });
    api.ui.copyText(lines.join("\n"));
    api.ui.showToast(t("toast_copied", mods.length));
  }

  function computeDiff(baselineMods, currentMods) {
    const oldMap = {};
    const curMap = {};
    function modKey(m) {
      const baseJar = String(m.fileName || "").replace(/\.jar(\.disabled)?$/i, "").toLowerCase();
      return (m.id ? String(m.id).toLowerCase() + "::" : "") + baseJar;
    }
    baselineMods.forEach(m => { oldMap[modKey(m)] = m; });
    currentMods.forEach(m => { curMap[modKey(m)] = m; });

    const added = [];
    const removed = [];
    const updated = [];
    const toggled = [];

    Object.keys(curMap).forEach(k => {
      const c = curMap[k];
      const o = oldMap[k];
      if (!o) {
        added.push(c);
      } else {
        if (String(o.version || "") !== String(c.version || "")) {
          updated.push({ mod: c, oldVersion: o.version || "?", newVersion: c.version || "?" });
        }
        if (Boolean(o.isEnabled) !== Boolean(c.isEnabled)) {
          toggled.push(c);
        }
      }
    });

    Object.keys(oldMap).forEach(k => {
      if (!curMap[k]) removed.push(oldMap[k]);
    });

    return { added: added, removed: removed, updated: updated, toggled: toggled };
  }

  function renderProfileView(inst) {
    if (!inst) {
      return [
        { type: "heading", text: t("nav_title"), subtitle: t("subtitle") },
        { type: "text", text: t("empty_profile"), muted: true }
      ];
    }

    const currentMods = api.instances.getMods(inst.id) || [];
    const activeCount = currentMods.filter(m => m.isEnabled).length;
    const baseline = readBaseline(inst.id);

    const blocks = [
      { type: "heading", text: inst.name, subtitle: t("subtitle") },
      {
        type: "row",
        spacing: 8,
        children: [
          { type: "badge", text: t("badge_mods", activeCount, currentMods.length), tone: "accent" },
          { type: "button", text: t("btn_save_snap"), style: "primary", onClick: () => saveBaseline(inst) },
          { type: "button", text: t("btn_copy_list"), style: "sub", onClick: () => copyModlist(inst) }
        ]
      }
    ];

    if (!baseline) {
      blocks.push({
        type: "card",
        title: t("nav_title"),
        children: [{ type: "text", text: t("no_snap_yet"), muted: true }]
      });
    } else {
      const diff = computeDiff(baseline.mods || [], currentMods);
      const totalChanges = diff.added.length + diff.removed.length + diff.updated.length + diff.toggled.length;
      if (totalChanges === 0) {
        blocks.push({
          type: "card",
          title: t("card_diff", baseline.savedAt),
          children: [{ type: "text", text: t("no_diff", baseline.savedAt), muted: true }]
        });
      } else {
        const items = [];
        diff.added.forEach(m => items.push({ title: m.name, subtitle: m.fileName, rightText: t("kind_added") }));
        diff.removed.forEach(m => items.push({ title: m.name, subtitle: m.fileName, rightText: t("kind_removed") }));
        diff.updated.forEach(u => items.push({ title: u.mod.name, subtitle: u.oldVersion + " -> " + u.newVersion, rightText: t("kind_updated") }));
        diff.toggled.forEach(m => items.push({ title: m.name, subtitle: m.fileName, rightText: m.isEnabled ? t("state_enabled") : t("state_disabled") }));

        blocks.push({
          type: "card",
          title: t("card_diff", baseline.savedAt),
          children: [
            { type: "text", text: t("badge_diff", diff.added.length, diff.removed.length, diff.updated.length, diff.toggled.length), muted: true },
            { type: "list", items: items }
          ]
        });
      }
    }

    if (currentMods.length > 0) {
      blocks.push({
        type: "card",
        title: t("card_current", currentMods.length),
        children: [
          {
            type: "list",
            items: currentMods.slice(0, 40).map(m => ({
              title: m.name,
              subtitle: (m.id ? m.id + " · " : "") + (m.version || m.fileName),
              rightText: m.isEnabled ? t("state_enabled") : t("state_disabled")
            }))
          }
        ]
      });
    }

    return blocks;
  }

  function redraw() {
    if (sidebarHandle) {
      sidebarHandle.setTitle(t("nav_title"));
      sidebarHandle.update(renderProfileView(api.instances.getSelected()));
    }
    Object.keys(tabHandles).forEach(id => {
      const h = tabHandles[id];
      if (!h) return;
      h.setTitle(t("tab_title"));
      h.update(renderProfileView(api.instances.getById(id)));
    });
    api.ui.addInstanceAction({
      id: "modpack-pulse-copy",
      title: t("action_copy"),
      placement: "modsToolbar",
      order: 150,
      run: inst => copyModlist(inst)
    });
  }

  const diffSvg = "M4 6h16v2H4V6zm0 5h16v2H4v-2zm0 5h10v2H4v-2zm13 0l3 3-3 3v-2h-3v-2h3v-2z";

  sidebarHandle = api.ui.addSidebarPage({
    id: "modpack-pulse-sidebar",
    title: t("nav_title"),
    iconSvg: diffSvg,
    order: 230,
    render: () => renderProfileView(api.instances.getSelected())
  });

  api.ui.addInstanceTab({
    id: "modpack-pulse-tab",
    title: t("tab_title"),
    iconSvg: diffSvg,
    order: 230,
    render: (inst, ctx) => {
      tabHandles[inst.id] = ctx;
      return renderProfileView(inst);
    }
  });

  api.ui.addInstanceAction({
    id: "modpack-pulse-copy",
    title: t("action_copy"),
    placement: "modsToolbar",
    order: 150,
    run: inst => copyModlist(inst)
  });

  api.onInstanceSelected(() => redraw());
  api.onLanguageChanged(nextLang => {
    lang = normalizeLang(nextLang);
    redraw();
  });
}
