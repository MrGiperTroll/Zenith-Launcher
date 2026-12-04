export const manifest = {
  id: "crash-doctor",
  name: "Crash Doctor",
  version: "1.0.0",
  author: "Zenith Team",
  description: "Analyzes Minecraft crash reports, logs, and mod conflicts across loaders with one-click repair options.",
  permissions: ["fs.instances"]
};

export const settings = [
  {
    key: "autoToastOnCrash",
    type: "bool",
    title: "Notify after unexpected exit",
    description: "Show a diagnostic summary toast whenever Minecraft closes with an error.",
    default: true
  },
  {
    key: "saveHistory",
    type: "bool",
    title: "Save diagnostic reports",
    description: "Keep the most recent diagnostic report per profile in plugin storage.",
    default: true
  }
];

const STACK_BLACKLIST = {
  net: 1, minecraft: 1, mojang: 1, com: 1, org: 1, java: 1, javax: 1, sun: 1, jdk: 1,
  cpw: 1, minecraftforge: 1, forge: 1, fml: 1, neoforged: 1, modlauncher: 1, fabricmc: 1,
  quiltmc: 1, spongepowered: 1, lwjgl: 1, io: 1, netty: 1, it: 1, unimi: 1, fastutil: 1,
  google: 1, apache: 1, electronwill: 1, nightconfig: 1, paulscode: 1, oshi: 1,
  client: 1, server: 1, common: 1, world: 1, block: 1, item: 1, entity: 1, gui: 1,
  renderer: 1, render: 1, core: 1, impl: 1, api: 1, util: 1, lib: 1, mod: 1, mods: 1,
  mixin: 1, mixins: 1, loader: 1, launch: 1, launcher: 1, main: 1, asm: 1, knot: 1,
  objectweb: 1, preinit: 1, init: 1, setup: 1, registry: 1, events: 1, event: 1,
  network: 1, channel: 1, config: 1, gen: 1, chunk: 1, shader: 1, plugin: 1
};

const I18N = {
  en: {
    nav_title: "Crash Doctor",
    tab_title: "Diagnostics",
    heading_sub: "Automatic crash root-cause analysis and one-click recovery.",
    empty_title: "No crashes detected yet",
    empty_desc: "When a profile exits with an error, Crash Doctor inspects crash reports, latest.log, JVM logs, and active mods here.",
    btn_scan_selected: "Inspect selected profile logs",
    btn_scan_this: "Inspect profile logs",
    btn_launch_again: "Launch profile",
    btn_copy_summary: "Copy summary",
    btn_open_crash: "Open crash-reports",
    btn_open_mods: "Open Mods",
    btn_open_settings: "Profile settings",
    btn_open_logs: "Open Logs",
    btn_open_config: "Open config folder",
    badge_exit: "Exit code: {0}",
    badge_no_errors: "No fatal pattern matched",
    card_causes: "Detected Causes & Fixes",
    card_applied: "Applied Changes",
    card_evidence: "Key Log Lines",
    no_causes_desc: "No specific crash pattern was found in recent logs.",
    fix_ram: "Increase RAM to {0} MB",
    fix_ram_high: "Set RAM to {0} MB",
    fix_reset_java: "Use Recommended Java",
    fix_disable_mod: "Disable {0}",
    fix_enable_mod: "Re-enable {0}",
    fix_remove_jvm_flag: "Remove {0}",
    fix_clear_jvm_args: "Clear profile JVM arguments",
    fix_backup_config: "Reset broken config ({0})",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "Checked {0}: no crash signature found.",
    toast_fix_ram: "Updated RAM to {0} MB for {1}.",
    toast_fix_java: "Switched {0} back to Recommended Java.",
    toast_fix_jvm: "Updated JVM arguments for {0}.",
    toast_fix_mod_off: "Disabled mod {0}.",
    toast_fix_mod_on: "Re-enabled mod {0}.",
    toast_fix_config: "Moved broken config to {0}.",
    toast_fix_failed: "Failed to apply fix: {0}",
    toast_copied: "Diagnostic summary copied.",
    no_profile: "Select a profile first.",
    applied_note: "Applied",

    r_java_old_t: "Java version is too old (requires Java {0})",
    r_java_old_d: "A mod or Minecraft build was compiled for Java {0} (class file version {1}), which cannot run on the active Java runtime.",
    r_java_high_t: "Java version is too new for legacy Forge/mods",
    r_java_high_d: "Legacy Forge or older mods require Java 8 and fail on modern JDK modules.",
    r_java_openj9_t: "Unsupported OpenJ9 JVM detected",
    r_java_openj9_d: "Eclipse OpenJ9 is incompatible with Forge/Fabric mixin transformers. Switch to HotSpot / Adoptium Java.",
    r_java_32bit_t: "32-bit JVM or reserved heap overflow",
    r_java_32bit_d: "The JVM could not reserve enough heap memory (32-bit Java or excessive -Xmx).",
    r_jvm_flag_t: "Unrecognized JVM flag: {0}",
    r_jvm_flag_d: "Java rejected custom launch option '{0}' on startup.",
    r_oom_heap_t: "Out of memory (Java Heap Space / GC limit)",
    r_oom_heap_d: "Allocated RAM ({0} MB) was exhausted during loading or gameplay (system RAM: {1} MB).",
    r_oom_direct_t: "Direct buffer / native memory exhausted",
    r_oom_direct_d: "Rendering or chunk mods ran out of native off-heap memory.",
    r_mod_conflict_t: "Conflicting mods detected ({0} vs {1})",
    r_mod_conflict_d: "Installed mods declare an explicit incompatibility or clash with each other.",
    r_mod_missing_t: "Missing or incompatible mod dependency ({0} -> {1})",
    r_mod_missing_d: "Mod loader cannot satisfy required dependency constraints for installed mods.",
    r_mod_dup_t: "Duplicate mod installed ({0})",
    r_mod_dup_d: "Multiple files provide the same mod ID in the mods folder.",
    r_mod_config_t: "Corrupted mod config file ({0})",
    r_mod_config_d: "NightConfig / loader failed parsing configuration file '{0}'.",
    r_mod_mixin_t: "Mod crash or Mixin injection failure ({0})",
    r_mod_mixin_d: "Code transformation or initialization failed inside a mod.",
    r_optifine_t: "OptiFine incompatible with current loader or mods",
    r_optifine_d: "OptiFine conflicts with NeoForge, modern Forge services, or Sodium/Iris rendering mods.",
    r_gl_driver_t: "OpenGL / Graphics driver or overlay failure",
    r_gl_driver_d: "LWJGL/GLFW failed creating an OpenGL context or crashed in GPU driver / overlay software (e.g. RTSS, Instant Replay).",
    r_unknown_t: "Unexpected game exit (code {0})",
    r_unknown_d: "Game closed with an error without a known signature. Review key log lines below."
  },
  ru: {
    nav_title: "Доктор крашей",
    tab_title: "Диагностика",
    heading_sub: "Точный разбор крашей Minecraft и варианты исправления в один клик.",
    empty_title: "Крашей пока не зафиксировано",
    empty_desc: "При аварийном завершении игры плагин разберёт краш-репорт, latest.log, лог JVM и список модов.",
    btn_scan_selected: "Проверить логи выбранного профиля",
    btn_scan_this: "Проверить логи профиля",
    btn_launch_again: "Запустить сборку",
    btn_copy_summary: "Копировать сводку",
    btn_open_crash: "Открыть crash-reports",
    btn_open_mods: "Открыть моды",
    btn_open_settings: "Настройки профиля",
    btn_open_logs: "Открыть логи",
    btn_open_config: "Открыть config",
    badge_exit: "Код выхода: {0}",
    badge_no_errors: "Критических сигнатур не найдено",
    card_causes: "Причины и варианты исправления",
    card_applied: "Применённые исправления",
    card_evidence: "Ключевые строки из лога",
    no_causes_desc: "В последних логах не обнаружено известных паттернов сбоя.",
    fix_ram: "Увеличить RAM до {0} МБ",
    fix_ram_high: "Задать RAM {0} МБ",
    fix_reset_java: "Переключить на рекомендованную Java",
    fix_disable_mod: "Отключить {0}",
    fix_enable_mod: "Включить обратно {0}",
    fix_remove_jvm_flag: "Удалить флаг {0}",
    fix_clear_jvm_args: "Очистить JVM-аргументы профиля",
    fix_backup_config: "Сбросить битый конфиг ({0})",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "Проверено ({0}): ошибок запуска не найдено.",
    toast_fix_ram: "Лимит RAM для {1} обновлён до {0} МБ.",
    toast_fix_java: "Для {0} выбрана рекомендованная Java.",
    toast_fix_jvm: "JVM-аргументы профиля {0} обновлены.",
    toast_fix_mod_off: "Мод {0} отключён.",
    toast_fix_mod_on: "Мод {0} снова включён.",
    toast_fix_config: "Повреждённый конфиг перенесён в {0}.",
    toast_fix_failed: "Не удалось применить фикс: {0}",
    toast_copied: "Диагностическая сводка скопирована.",
    no_profile: "Сначала выберите профиль.",
    applied_note: "Применено",

    r_java_old_t: "Устаревшая версия Java (требуется Java {0})",
    r_java_old_d: "Игра или мод скомпилированы под Java {0} (class file version {1}) и не могут запуститься на текущей Java.",
    r_java_high_t: "Слишком новая версия Java для старого Forge",
    r_java_high_d: "Старые версии Forge/модов требуют Java 8 и падают на современных модулях JDK.",
    r_java_openj9_t: "Обнаружена неподдерживаемая JVM OpenJ9",
    r_java_openj9_d: "OpenJ9 несовместим с Mixin/Forge. Используйте стандартную HotSpot / Adoptium Java.",
    r_java_32bit_t: "32-битная Java или превышен резерв памяти",
    r_java_32bit_d: "JVM не смогла выделить запрошенную кучу (используется 32-битная Java или слишком большой -Xmx).",
    r_jvm_flag_t: "Неизвестный JVM-аргумент: {0}",
    r_jvm_flag_d: "Java отклонила пользовательский флаг запуска '{0}'.",
    r_oom_heap_t: "Нехватка памяти (OutOfMemoryError / GC)",
    r_oom_heap_d: "Выделенной памяти ({0} МБ) не хватило при загрузке или игре (всего в системе: {1} МБ).",
    r_oom_direct_t: "Исчерпана нативная Direct-память",
    r_oom_direct_d: "Моды рендеринга или чанков исчерпали внекучевую память буферов.",
    r_mod_conflict_t: "Конфликт модов ({0} и {1})",
    r_mod_conflict_d: "Установленные моды несовместимы друг с другом или конфликтуют по зависимостям.",
    r_mod_missing_t: "Отсутствует или не подходит зависимость ({0} -> {1})",
    r_mod_missing_d: "Загрузчик модов не смог разрешить обязательные зависимости.",
    r_mod_dup_t: "Обнаружен дубликат мода ({0})",
    r_mod_dup_d: "В папке mods найдено несколько файлов с одним и тем же Mod ID.",
    r_mod_config_t: "Повреждён файл конфигурации ({0})",
    r_mod_config_d: "Ошибка разбора конфига '{0}' парсером NightConfig или загрузчиком.",
    r_mod_mixin_t: "Сбой мода или инъекции Mixin ({0})",
    r_mod_mixin_d: "Во время инициализации или трансформации байткода произошёл сбой внутри мода.",
    r_optifine_t: "OptiFine несовместим со сборкой",
    r_optifine_d: "OptiFine конфликтует с NeoForge, рядом версий Forge или с модами Sodium / Iris.",
    r_gl_driver_t: "Сбой OpenGL, драйвера GPU или оверлея",
    r_gl_driver_d: "Не удалось создать контекст OpenGL или произошёл нативный сбой драйвера / оверлея (RTSS, ShadowPlay).",
    r_unknown_t: "Нештатное завершение игры (код {0})",
    r_unknown_d: "Игра завершилась с ошибкой без известной сигнатуры. Проверьте ключевые строки лога ниже."
  },
  uk: {
    nav_title: "Доктор крашів",
    tab_title: "Діагностика",
    heading_sub: "Точний розбір крашів Minecraft і варіанти виправлення в один клік.",
    empty_title: "Крашів ще не зафіксовано",
    empty_desc: "Після аварійного завершення гри плагін перевірить краш-репорт, latest.log, журнал JVM і список модів.",
    btn_scan_selected: "Перевірити логи вибраного профілю",
    btn_scan_this: "Перевірити логи профілю",
    btn_launch_again: "Запустити збірку",
    btn_copy_summary: "Копіювати зведення",
    btn_open_crash: "Відкрити crash-reports",
    btn_open_mods: "Відкрити моди",
    btn_open_settings: "Налаштування профілю",
    btn_open_logs: "Відкрити логи",
    btn_open_config: "Відкрити config",
    badge_exit: "Код виходу: {0}",
    badge_no_errors: "Критичних сигнатур не знайдено",
    card_causes: "Причини та варіанти виправлення",
    card_applied: "Застосовані виправлення",
    card_evidence: "Ключові рядки журналу",
    no_causes_desc: "В останніх журналах не знайдено відомих сигнатур збою.",
    fix_ram: "Збільшити RAM до {0} МБ",
    fix_ram_high: "Встановити RAM {0} МБ",
    fix_reset_java: "Перемкнути на рекомендовану Java",
    fix_disable_mod: "Вимкнути {0}",
    fix_enable_mod: "Увімкнути знову {0}",
    fix_remove_jvm_flag: "Видалити прапорець {0}",
    fix_clear_jvm_args: "Очистити JVM-аргументи профілю",
    fix_backup_config: "Скинути пошкоджений конфіг ({0})",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "Перевірено ({0}): помилок запуску не знайдено.",
    toast_fix_ram: "Ліміт RAM для {1} оновлено до {0} МБ.",
    toast_fix_java: "Для {0} вибрано рекомендовану Java.",
    toast_fix_jvm: "JVM-аргументи профілю {0} оновлено.",
    toast_fix_mod_off: "Мод {0} вимкнено.",
    toast_fix_mod_on: "Мод {0} знову увімкнено.",
    toast_fix_config: "Пошкоджений конфіг переміщено до {0}.",
    toast_fix_failed: "Не вдалося застосувати виправлення: {0}",
    toast_copied: "Діагностичне зведення скопійовано.",
    no_profile: "Спочатку виберіть профіль.",
    applied_note: "Застосовано",

    r_java_old_t: "Застаріла версія Java (потрібна Java {0})",
    r_java_old_d: "Гра або мод скомпільовані для Java {0} (версія класу {1}) і не запускаються на поточній Java.",
    r_java_high_t: "Занадто нова Java для старого Forge",
    r_java_high_d: "Старі версії Forge і модів вимагають Java 8.",
    r_java_openj9_t: "Виявлено несумісну JVM OpenJ9",
    r_java_openj9_d: "OpenJ9 не підтримується Forge/Fabric Mixin. Використовуйте HotSpot / Adoptium Java.",
    r_java_32bit_t: "32-бітна Java або перевищено резерв пам'яті",
    r_java_32bit_d: "JVM не змогла зарезервувати достатньо пам'яті.",
    r_jvm_flag_t: "Невідомий прапорець JVM: {0}",
    r_jvm_flag_d: "Java відхилила параметр запуску '{0}'.",
    r_oom_heap_t: "Нестача пам'яті (OutOfMemoryError)",
    r_oom_heap_d: "Виділеної RAM ({0} МБ) забракло (у системі доступно: {1} МБ).",
    r_oom_direct_t: "Вичерпано нативну Direct-пам'ять",
    r_oom_direct_d: "Моди рендерингу або чанків вичерпали позакучову пам'ять.",
    r_mod_conflict_t: "Конфлікт модів ({0} і {1})",
    r_mod_conflict_d: "Встановлені моди несумісні один з одним.",
    r_mod_missing_t: "Відсутня або несумісна залежність ({0} -> {1})",
    r_mod_missing_d: "Завантажувач модів не зміг розв'язати обов'язкові залежності.",
    r_mod_dup_t: "Виявлено дублікат мода ({0})",
    r_mod_dup_d: "У папці mods знайдено кілька файлів із тим самим Mod ID.",
    r_mod_config_t: "Пошкоджено файл конфігурації ({0})",
    r_mod_config_d: "Помилка читання конфігурації '{0}'.",
    r_mod_mixin_t: "Збій мода або Mixin ({0})",
    r_mod_mixin_d: "Помилка під час ініціалізації мода чи ін'єкції Mixin.",
    r_optifine_t: "OptiFine несумісний зі збіркою",
    r_optifine_d: "OptiFine конфліктує з NeoForge, сучасним Forge або Sodium / Iris.",
    r_gl_driver_t: "Збій OpenGL, драйвера GPU або оверлея",
    r_gl_driver_d: "Помилка створення контексту OpenGL або нативний збій драйвера / оверлея.",
    r_unknown_t: "Аварійне завершення гри (код {0})",
    r_unknown_d: "Гра завершилася з невідомою помилкою. Перевірте рядки журналу нижче."
  },
  de: {
    nav_title: "Crash-Doktor",
    tab_title: "Diagnose",
    heading_sub: "Präzise Absturzanalyse für Minecraft mit Ein-Klick-Reparaturen.",
    empty_title: "Noch keine Abstürze erkannt",
    empty_desc: "Nach einem unerwarteten Beenden untersucht das Plugin Absturzberichte, latest.log, JVM-Logs und aktive Mods.",
    btn_scan_selected: "Logs des Profils prüfen",
    btn_scan_this: "Profillogs prüfen",
    btn_launch_again: "Profil starten",
    btn_copy_summary: "Bericht kopieren",
    btn_open_crash: "crash-reports öffnen",
    btn_open_mods: "Mods öffnen",
    btn_open_settings: "Profileinstellungen",
    btn_open_logs: "Logs öffnen",
    btn_open_config: "Config-Ordner öffnen",
    badge_exit: "Exit-Code: {0}",
    badge_no_errors: "Kein kritisches Muster gefunden",
    card_causes: "Erkannte Ursachen & Lösungen",
    card_applied: "Angewendete Änderungen",
    card_evidence: "Wichtige Log-Zeilen",
    no_causes_desc: "In den aktuellen Logs wurde keine bekannte Absturzsignatur gefunden.",
    fix_ram: "RAM auf {0} MB erhöhen",
    fix_ram_high: "RAM auf {0} MB setzen",
    fix_reset_java: "Empfohlenes Java verwenden",
    fix_disable_mod: "{0} deaktivieren",
    fix_enable_mod: "{0} wieder aktivieren",
    fix_remove_jvm_flag: "Flag {0} entfernen",
    fix_clear_jvm_args: "Profil-JVM-Argumente leeren",
    fix_backup_config: "Defekte Config zurücksetzen ({0})",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "{0} geprüft: keine Startfehler gefunden.",
    toast_fix_ram: "RAM für {1} auf {0} MB aktualisiert.",
    toast_fix_java: "{0} nutzt nun das empfohlene Java.",
    toast_fix_jvm: "JVM-Argumente für {0} aktualisiert.",
    toast_fix_mod_off: "Mod {0} deaktiviert.",
    toast_fix_mod_on: "Mod {0} wieder aktiviert.",
    toast_fix_config: "Defekte Config nach {0} verschoben.",
    toast_fix_failed: "Reparatur fehlgeschlagen: {0}",
    toast_copied: "Diagnosebericht kopiert.",
    no_profile: "Bitte zuerst ein Profil wählen.",
    applied_note: "Angewendet",

    r_java_old_t: "Java-Version zu alt (Java {0} erforderlich)",
    r_java_old_d: "Ein Mod oder Minecraft benötigt Java {0} (Class-Version {1}).",
    r_java_high_t: "Java-Version zu neu für älteres Forge",
    r_java_high_d: "Ältere Forge-Versionen benötigen Java 8.",
    r_java_openj9_t: "Nicht unterstützte OpenJ9-JVM erkannt",
    r_java_openj9_d: "OpenJ9 ist mit Forge/Fabric Mixins inkompatibel. Bitte HotSpot / Adoptium Java verwenden.",
    r_java_32bit_t: "32-Bit-JVM oder Heap-Limit überschritten",
    r_java_32bit_d: "Der zugewiesene Speicher konnte von Java nicht reserviert werden.",
    r_jvm_flag_t: "Unbekanntes JVM-Argument: {0}",
    r_jvm_flag_d: "Java hat die Startoption '{0}' abgelehnt.",
    r_oom_heap_t: "Nicht genügend Arbeitsspeicher (OutOfMemoryError)",
    r_oom_heap_d: "Der zugewiesene RAM ({0} MB) wurde ausgeschöpft (System: {1} MB).",
    r_oom_direct_t: "Direct-Buffer-Speicher erschöpft",
    r_oom_direct_d: "Rendering-Mods haben den nativen Off-Heap-Speicher erschöpft.",
    r_mod_conflict_t: "Mod-Konflikt erkannt ({0} vs. {1})",
    r_mod_conflict_d: "Zwei installierte Mods sind miteinander inkompatibel.",
    r_mod_missing_t: "Fehlende oder falsche Abhängigkeit ({0} -> {1})",
    r_mod_missing_d: "Der Mod-Loader konnte erforderliche Abhängigkeiten nicht auflösen.",
    r_mod_dup_t: "Doppelter Mod installiert ({0})",
    r_mod_dup_d: "Mehrere Dateien stellen dieselbe Mod-ID im mods-Ordner bereit.",
    r_mod_config_t: "Beschädigte Konfigurationsdatei ({0})",
    r_mod_config_d: "Konfiguration '{0}' konnte nicht geparst werden.",
    r_mod_mixin_t: "Mod-Absturz oder Mixin-Fehler ({0})",
    r_mod_mixin_d: "Fehler bei Bytecode-Mixin oder Initialisierung eines Mods.",
    r_optifine_t: "OptiFine inkompatibel mit Loader/Mods",
    r_optifine_d: "OptiFine kollidiert mit NeoForge, aktuellem Forge oder Sodium / Iris.",
    r_gl_driver_t: "OpenGL- / Grafiktreiber- oder Overlay-Fehler",
    r_gl_driver_d: "OpenGL-Kontext konnte nicht initialisiert werden oder nativer Treiber-/Overlay-Absturz.",
    r_unknown_t: "Unerwartetes Spielende (Code {0})",
    r_unknown_d: "Das Spiel wurde ohne bekanntes Absturzmuster beendet."
  },
  fr: {
    nav_title: "Docteur Crash",
    tab_title: "Diagnostics",
    heading_sub: "Analyse précise des plantages Minecraft avec correctifs en un clic.",
    empty_title: "Aucun plantage détecté",
    empty_desc: "Lorsqu'un profil s'arrête avec une erreur, les rapports, latest.log, logs JVM et mods sont analysés ici.",
    btn_scan_selected: "Analyser les logs du profil",
    btn_scan_this: "Analyser les logs",
    btn_launch_again: "Lancer le profil",
    btn_copy_summary: "Copier le résumé",
    btn_open_crash: "Ouvrir crash-reports",
    btn_open_mods: "Ouvrir Mods",
    btn_open_settings: "Paramètres du profil",
    btn_open_logs: "Ouvrir Logs",
    btn_open_config: "Ouvrir dossier config",
    badge_exit: "Code de sortie : {0}",
    badge_no_errors: "Aucune signature critique trouvée",
    card_causes: "Causes et solutions proposées",
    card_applied: "Actions appliquées",
    card_evidence: "Lignes clés du journal",
    no_causes_desc: "Aucun motif d'erreur connu n'a été détecté dans les journaux récents.",
    fix_ram: "Augmenter la RAM à {0} Mo",
    fix_ram_high: "Définir la RAM à {0} Mo",
    fix_reset_java: "Utiliser Java recommandé",
    fix_disable_mod: "Désactiver {0}",
    fix_enable_mod: "Réactiver {0}",
    fix_remove_jvm_flag: "Supprimer {0}",
    fix_clear_jvm_args: "Effacer les arguments JVM",
    fix_backup_config: "Réinitialiser la config ({0})",
    toast_crash_found: "{0} : {1}",
    toast_scanned_clean: "{0} vérifié : aucune erreur détectée.",
    toast_fix_ram: "RAM de {1} mise à jour à {0} Mo.",
    toast_fix_java: "{0} utilise désormais Java recommandé.",
    toast_fix_jvm: "Arguments JVM mis à jour pour {0}.",
    toast_fix_mod_off: "Mod {0} désactivé.",
    toast_fix_mod_on: "Mod {0} réactivé.",
    toast_fix_config: "Configuration déplacée vers {0}.",
    toast_fix_failed: "Échec du correctif : {0}",
    toast_copied: "Résumé copié dans le presse-papiers.",
    no_profile: "Sélectionnez d'abord un profil.",
    applied_note: "Appliqué",

    r_java_old_t: "Version de Java trop ancienne (Java {0} requis)",
    r_java_old_d: "Un mod ou Minecraft exige Java {0} (version de classe {1}).",
    r_java_high_t: "Version de Java trop récente pour cet ancien Forge",
    r_java_high_d: "Les anciennes versions de Forge nécessitent Java 8.",
    r_java_openj9_t: "JVM OpenJ9 non prise en charge",
    r_java_openj9_d: "OpenJ9 est incompatible avec Mixin. Utilisez HotSpot / Adoptium Java.",
    r_java_32bit_t: "JVM 32 bits ou mémoire maximale dépassée",
    r_java_32bit_d: "La JVM n'a pas pu réserver suffisamment de mémoire.",
    r_jvm_flag_t: "Option JVM inconnue : {0}",
    r_jvm_flag_d: "Java a refusé l'argument '{0}' au démarrage.",
    r_oom_heap_t: "Mémoire insuffisante (OutOfMemoryError)",
    r_oom_heap_d: "La RAM allouée ({0} Mo) est épuisée (système : {1} Mo).",
    r_oom_direct_t: "Mémoire Direct Buffer épuisée",
    r_oom_direct_d: "Les mods graphiques ont saturé la mémoire native.",
    r_mod_conflict_t: "Conflit de mods ({0} vs {1})",
    r_mod_conflict_d: "Des mods installés sont incompatibles entre eux.",
    r_mod_missing_t: "Dépendance manquante ou incompatible ({0} -> {1})",
    r_mod_missing_d: "Le chargeur de mods n'a pas pu résoudre les dépendances.",
    r_mod_dup_t: "Mod en double détecté ({0})",
    r_mod_dup_d: "Plusieurs fichiers déclarent le même ID de mod.",
    r_mod_config_t: "Fichier de configuration corrompu ({0})",
    r_mod_config_d: "Erreur de lecture du fichier '{0}'.",
    r_mod_mixin_t: "Échec d'un mod ou de Mixin ({0})",
    r_mod_mixin_d: "Une erreur est survenue lors de l'injection Mixin ou du chargement d'un mod.",
    r_optifine_t: "OptiFine incompatible avec ce profil",
    r_optifine_d: "OptiFine entre en conflit avec NeoForge, Forge ou Sodium / Iris.",
    r_gl_driver_t: "Erreur OpenGL, pilote GPU ou superposition",
    r_gl_driver_d: "Échec d'initialisation OpenGL ou plantage natif du pilote / overlay.",
    r_unknown_t: "Arrêt inattendu du jeu (code {0})",
    r_unknown_d: "Le jeu s'est fermé avec une erreur sans signature reconnue."
  },
  tr: {
    nav_title: "Çökme Doktoru",
    tab_title: "Tanılama",
    heading_sub: "Minecraft çökme nedenlerini tespit eder ve tek tıkla çözümler sunar.",
    empty_title: "Henüz çökme algılanmadı",
    empty_desc: "Bir profil hatayla kapandığında çökme raporları, latest.log, JVM günlükleri ve modlar burada incelenir.",
    btn_scan_selected: "Seçili profil günlüklerini tara",
    btn_scan_this: "Profil günlüklerini tara",
    btn_launch_again: "Profili başlat",
    btn_copy_summary: "Özeti kopyala",
    btn_open_crash: "crash-reports aç",
    btn_open_mods: "Modları aç",
    btn_open_settings: "Profil ayarları",
    btn_open_logs: "Günlükleri aç",
    btn_open_config: "Config klasörünü aç",
    badge_exit: "Çıkış kodu: {0}",
    badge_no_errors: "Bilinen kritik desen bulunamadı",
    card_causes: "Tespit Edilen Nedenler ve Çözümler",
    card_applied: "Uygulanan Değişiklikler",
    card_evidence: "Önemli Günlük Satırları",
    no_causes_desc: "Son günlüklerde bilinen bir çökme deseni bulunamadı.",
    fix_ram: "RAM'i {0} MB değerine yükselt",
    fix_ram_high: "RAM'i {0} MB olarak ayarla",
    fix_reset_java: "Önerilen Java'yı kullan",
    fix_disable_mod: "{0} devre dışı bırak",
    fix_enable_mod: "{0} yeniden etkinleştir",
    fix_remove_jvm_flag: "{0} bayrağını kaldır",
    fix_clear_jvm_args: "Profil JVM argümanlarını temizle",
    fix_backup_config: "Bozuk yapılandırmayı sıfırla ({0})",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "{0} kontrol edildi: başlatma hatası bulunamadı.",
    toast_fix_ram: "{1} için RAM {0} MB olarak güncellendi.",
    toast_fix_java: "{0} için önerilen Java seçildi.",
    toast_fix_jvm: "{0} JVM argümanları güncellendi.",
    toast_fix_mod_off: "{0} modu devre dışı bırakıldı.",
    toast_fix_mod_on: "{0} modu tekrar etkinleştirildi.",
    toast_fix_config: "Bozuk yapılandırma {0} konumuna taşındı.",
    toast_fix_failed: "Düzeltme uygulanamadı: {0}",
    toast_copied: "Tanılama özeti kopyalandı.",
    no_profile: "Önce bir profil seçin.",
    applied_note: "Uygulandı",

    r_java_old_t: "Java sürümü çok eski (Java {0} gerekli)",
    r_java_old_d: "Bir mod veya Minecraft Java {0} (sınıf sürümü {1}) için derlenmiş.",
    r_java_high_t: "Java sürümü eski Forge için çok yeni",
    r_java_high_d: "Eski Forge sürümleri Java 8 gerektirir.",
    r_java_openj9_t: "Desteklenmeyen OpenJ9 JVM algılandı",
    r_java_openj9_d: "OpenJ9, Forge/Fabric Mixin ile uyumsuz. HotSpot / Adoptium Java kullanın.",
    r_java_32bit_t: "32-bit JVM veya bellek sınırı aşıldı",
    r_java_32bit_d: "JVM istenen yığın belleğini ayıramadı.",
    r_jvm_flag_t: "Tanınmayan JVM seçeneği: {0}",
    r_jvm_flag_d: "Java başlangıçta '{0}' seçeneğini reddetti.",
    r_oom_heap_t: "Yetersiz Bellek (OutOfMemoryError)",
    r_oom_heap_d: "Ayrılan RAM ({0} MB) tükendi (sistem: {1} MB).",
    r_oom_direct_t: "Direct Buffer belleği tükendi",
    r_oom_direct_d: "Görselleştirme modları yerel bellek sınırına ulaştı.",
    r_mod_conflict_t: "Çakışan modlar ({0} ve {1})",
    r_mod_conflict_d: "Yüklü modlar birbirleriyle uyumsuzdur.",
    r_mod_missing_t: "Eksik veya uyumsuz bağımlılık ({0} -> {1})",
    r_mod_missing_d: "Mod yükleyici zorunlu bağımlılıkları çözümleyemedi.",
    r_mod_dup_t: "Yinelenen mod algılandı ({0})",
    r_mod_dup_d: "mods klasöründe aynı Mod ID'ye sahip birden fazla dosya var.",
    r_mod_config_t: "Bozuk yapılandırma dosyası ({0})",
    r_mod_config_d: "'{0}' yapılandırma dosyası okunamadı.",
    r_mod_mixin_t: "Mod veya Mixin hatası ({0})",
    r_mod_mixin_d: "Mod yüklenirken veya Mixin uygulanırken hata oluştu.",
    r_optifine_t: "OptiFine bu yükleyici veya modlarla uyumsuz",
    r_optifine_d: "OptiFine, NeoForge, güncel Forge veya Sodium / Iris ile çakışır.",
    r_gl_driver_t: "OpenGL, GPU sürücüsü veya yer paylaşımı hatası",
    r_gl_driver_d: "OpenGL bağlamı oluşturulamadı veya grafik sürücüsü çöktü.",
    r_unknown_t: "Beklenmeyen oyun çıkışı (kod {0})",
    r_unknown_d: "Oyun bilinen bir imza olmadan hatayla kapandı."
  }
};

export function register(api) {
  let currentLang = normalizeLang(api.launcher.getLanguage ? api.launcher.getLanguage() : "en");
  let sidebarHandle = null;
  let lastGlobalReport = null;
  const reportsByInstance = {};
  const tabHandlesByInstance = {};

  function normalizeLang(code) {
    const clean = String(code || "en").trim().toLowerCase().split(/[-_]/)[0];
    return I18N[clean] ? clean : "en";
  }

  function t(key) {
    const args = arguments;
    const dict = I18N[currentLang] || I18N.en;
    let str = dict[key] !== undefined ? dict[key] : (I18N.en[key] !== undefined ? I18N.en[key] : key);
    for (let i = 1; i < args.length; i++) {
      str = str.replace(new RegExp("\\{" + (i - 1) + "\\}", "g"), String(args[i] == null ? "" : args[i]));
    }
    return str;
  }

  function safeReadLimited(path, maxChars) {
    if (!path) return "";
    try {
      if (!api.fs.exists(path)) return "";
      const text = api.fs.readText(path) || "";
      if (text.length <= maxChars) return text;
      return text.slice(0, Math.floor(maxChars * 0.35)) + "\n...\n" + text.slice(text.length - Math.floor(maxChars * 0.65));
    } catch (e) {
      api.log.warn("Crash Doctor read skipped (" + path + "): " + e);
      return "";
    }
  }

  function findLatestCrashFile(instancePath) {
    if (!instancePath) return null;
    try {
      const crashDir = api.fs.join(instancePath, "crash-reports");
      if (!api.fs.dirExists(crashDir)) return null;
      const files = api.fs.listDir(crashDir).filter(f => /\.txt$/i.test(f));
      if (files.length === 0) return null;
      files.sort();
      return files[files.length - 1];
    } catch (e) {
      return null;
    }
  }

  function cleanId(raw) {
    return String(raw || "").trim().toLowerCase().replace(/^['"`\s]+|['"`\s,;:.]+$/g, "");
  }

  function normKey(raw) {
    return cleanId(raw).replace(/[-_.]/g, "");
  }

  function matchMod(token, mods) {
    const clean = cleanId(token);
    const stripped = normKey(token);
    if (!clean || clean.length < 2) return null;
    if (clean === "minecraft" || clean === "java" || clean === "forge" || clean === "neoforge" || clean === "fabric" || clean === "fabricloader" || clean === "quilt_loader") {
      return null;
    }

    for (let i = 0; i < mods.length; i++) {
      const m = mods[i];
      if (!m) continue;
      if (cleanId(m.id) === clean || normKey(m.id) === stripped) return m;
      if (cleanId(m.name) === clean || normKey(m.name) === stripped) return m;
      const jarStem = cleanId((m.fileName || "").replace(/\.jar(\.disabled)?$/i, ""));
      if (jarStem === clean || normKey(jarStem).indexOf(stripped) === 0) return m;
    }

    if (stripped.length >= 4) {
      for (let i = 0; i < mods.length; i++) {
        const m = mods[i];
        const jarNorm = normKey((m.fileName || "").replace(/\.jar(\.disabled)?$/i, ""));
        if (jarNorm.indexOf(stripped) >= 0) return m;
      }
    }
    return null;
  }

  function extractStackSuspects(blob, mods) {
    const found = [];
    const seenIds = {};
    function pushMod(mod) {
      if (!mod) return;
      const key = mod.fileName || mod.id;
      if (seenIds[key]) return;
      seenIds[key] = true;
      found.push(mod);
    }

    // 1. Explicit Suspects / ModID headers (HMCL + PCL2 + Forge + Fabric patterns)
    const headerPatterns = [
      /Mixin[^.\n]*from mod ([A-Za-z0-9_-]+)/gi,
      /Mixin plugin failed[^.\n]*for mod ([A-Za-z0-9_-]+)/gi,
      /([A-Za-z0-9_-]+)\.mixins\.json/gi,
      /LoaderExceptionModCrash:\s*Caught exception from [^\(\n]+\(([^)\n]+)\)/gi,
      /Caught exception from ([A-Za-z0-9_ .-]+)/gi,
      /Failed to create mod instance\.\s*ModID:\s*([A-Za-z0-9_-]+)/gi,
      /provided by '([A-Za-z0-9_-]+)'/gi,
      /-- MOD ([A-Za-z0-9_-]+)/gi,
      /Mod File:\s*([^\r\n\\\/]+\.jar)/gi
    ];

    for (let p = 0; p < headerPatterns.length; p++) {
      const re = headerPatterns[p];
      let m;
      while ((m = re.exec(blob)) !== null) {
        pushMod(matchMod(m[1], mods));
        if (found.length >= 5) return found;
      }
    }

    // 2. Stacktrace package segments (ignoring blacklisted packages)
    const stackRe = /\bat\s+([A-Za-z0-9_$.]+)\(/g;
    let sm;
    let scannedFrames = 0;
    while ((sm = stackRe.exec(blob)) !== null && scannedFrames < 90) {
      scannedFrames++;
      const parts = sm[1].split(".");
      for (let i = 0; i < Math.min(parts.length - 1, 5); i++) {
        const seg = cleanId(parts[i]);
        if (seg.length < 3 || STACK_BLACKLIST[seg]) continue;
        const matched = matchMod(seg, mods);
        if (matched) {
          pushMod(matched);
          if (found.length >= 4) return found;
        }
      }
    }

    return found;
  }

  function extractKeyLines(blob) {
    const lines = String(blob || "").split(/\r?\n/);
    const hits = [];
    for (let i = 0; i < lines.length; i++) {
      const line = lines[i].trim();
      if (!line) continue;
      if (
        /Exception|Error:|Caused by:|FATAL|CRITICAL|MixinApplyError|ModResolutionException|ModLoadingException|GLFW|OutOfMemoryError|UnsupportedClassVersionError|Unrecognized option|Suspected Mod/i.test(line)
      ) {
        hits.push(line.length > 220 ? line.slice(0, 217) + "..." : line);
        if (hits.length >= 12) break;
      }
    }
    return hits;
  }

  function analyzeCrash(params) {
    const inst = params.instance;
    const exitCode = Number(params.exitCode || 0);
    const crashPath = params.crashReportPath || null;
    const latestPath = params.latestLogPath || null;
    const jvmErrPath = params.jvmErrorLogPath || null;

    const crashText = safeReadLimited(crashPath, 45000);
    const latestText = safeReadLimited(latestPath, 45000);
    const jvmErrText = safeReadLimited(jvmErrPath, 24000);
    const tailText = Array.isArray(params.tailLogs) ? params.tailLogs.join("\n") : "";

    const blob = [crashText, jvmErrText, latestText, tailText].filter(Boolean).join("\n");
    const mods = api.instances.getMods(inst.id) || [];
    const enabledMods = mods.filter(m => m && m.isEnabled);
    const instSettings = api.instances.getSettings(inst.id) || {
      effectiveRamMb: 4096,
      systemMemoryMb: 8192
    };

    const causes = [];
    const addedCauseIds = {};
    function pushCause(cause) {
      if (addedCauseIds[cause.ruleId]) return;
      addedCauseIds[cause.ruleId] = true;
      causes.push(cause);
    }

    // 1. Java compatibility / OpenJ9 / 32-bit / Invalid JVM flag
    const classVerMatch = /UnsupportedClassVersionError:[^\r\n]*class file version (\d+)/i.exec(blob)
      || /Unsupported class file major version (\d+)/i.exec(blob);
    if (classVerMatch) {
      const major = parseInt(classVerMatch[1], 10);
      const requiredJava = major >= 46 ? Math.max(8, major - 44) : 17;
      pushCause({
        ruleId: "java_too_old",
        titleKey: "r_java_old_t",
        titleArgs: [requiredJava],
        descKey: "r_java_old_d",
        descArgs: [requiredJava, major],
        fixes: [
          { id: "reset_java:" + requiredJava, kind: "reset_java", style: "primary", labelKey: "fix_reset_java", labelArgs: [] },
          { id: "open_settings:java", kind: "open_settings", tab: "Settings", style: "sub", labelKey: "btn_open_settings", labelArgs: [] }
        ]
      });
    }

    if (
      /java\.lang\.ClassCastException:\s*(?:java\.base\/jdk|class jdk\.)/i.test(blob) ||
      /ManifestEntryVerifier/i.test(blob) ||
      /NoSuchFieldException:\s*ucp/i.test(blob) ||
      /Unable to make protected final java\.lang\.Class/i.test(blob)
    ) {
      pushCause({
        ruleId: "java_too_new",
        titleKey: "r_java_high_t",
        titleArgs: [],
        descKey: "r_java_high_d",
        descArgs: [],
        fixes: [
          { id: "reset_java:8", kind: "reset_java", style: "primary", labelKey: "fix_reset_java", labelArgs: [] },
          { id: "open_settings:java_high", kind: "open_settings", tab: "Settings", style: "sub", labelKey: "btn_open_settings", labelArgs: [] }
        ]
      });
    }

    if (/Open J9 is not supported|OpenJ9 is incompatible|\.J9VMInternals\./i.test(blob)) {
      pushCause({
        ruleId: "java_openj9",
        titleKey: "r_java_openj9_t",
        titleArgs: [],
        descKey: "r_java_openj9_d",
        descArgs: [],
        fixes: [
          { id: "reset_java:openj9", kind: "reset_java", style: "primary", labelKey: "fix_reset_java", labelArgs: [] },
          { id: "open_settings:openj9", kind: "open_settings", tab: "Settings", style: "sub", labelKey: "btn_open_settings", labelArgs: [] }
        ]
      });
    }

    const badOptionMatch = /Unrecognized(?: VM)? option:\s*'?([^\r\n'"]+)'?/i.exec(blob);
    if (badOptionMatch) {
      const badFlag = badOptionMatch[1].trim().split(/\s+/)[0];
      pushCause({
        ruleId: "jvm_bad_flag",
        titleKey: "r_jvm_flag_t",
        titleArgs: [badFlag],
        descKey: "r_jvm_flag_d",
        descArgs: [badFlag],
        fixes: [
          { id: "remove_flag:" + badFlag, kind: "remove_jvm_flag", flag: badFlag, style: "primary", labelKey: "fix_remove_jvm_flag", labelArgs: [badFlag] },
          { id: "clear_jvm", kind: "clear_jvm_args", style: "danger", labelKey: "fix_clear_jvm_args", labelArgs: [] }
        ]
      });
    }

    if (/Invalid maximum heap size|Could not reserve enough space for .* object heap/i.test(blob)) {
      pushCause({
        ruleId: "java_32bit",
        titleKey: "r_java_32bit_t",
        titleArgs: [],
        descKey: "r_java_32bit_d",
        descArgs: [],
        fixes: [
          { id: "reset_java:32bit", kind: "reset_java", style: "primary", labelKey: "fix_reset_java", labelArgs: [] },
          { id: "open_settings:mem32", kind: "open_settings", tab: "Settings", style: "sub", labelKey: "btn_open_settings", labelArgs: [] }
        ]
      });
    }

    // 2. Out of memory (Heap vs Direct Buffer vs Native OS OOM)
    const isDirectOom = /OutOfMemoryError:\s*Direct buffer memory/i.test(blob);
    const isHeapOom = !isDirectOom && (/OutOfMemoryError|GC overhead limit exceeded|out of physical RAM|Out of Memory Error|Too small maximum heap|insufficient memory for the Java Runtime/i.test(blob) || exitCode === 137);
    if (isDirectOom) {
      const heavyRenderMod = enabledMods.find(m => /iris|oculus|sodium|embeddium|distant.?horizons|optifine/i.test(m.id + " " + m.fileName));
      const fixes = [];
      const curRam = instSettings.effectiveRamMb || 4096;
      const sysMb = instSettings.systemMemoryMb || 8192;
      const nextRam = Math.min(Math.max(4096, sysMb - 1024), curRam + 1024);
      if (nextRam > curRam) {
        fixes.push({ id: "ram:" + nextRam, kind: "set_ram", ramMb: nextRam, style: "primary", labelKey: "fix_ram", labelArgs: [nextRam] });
      }
      if (heavyRenderMod) {
        fixes.push({ id: "disable:" + heavyRenderMod.fileName, kind: "disable_mod", modFileName: heavyRenderMod.fileName, modName: heavyRenderMod.name, style: "sub", labelKey: "fix_disable_mod", labelArgs: [heavyRenderMod.name] });
      }
      fixes.push({ id: "open_mods:direct", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
      pushCause({
        ruleId: "oom_direct",
        titleKey: "r_oom_direct_t",
        titleArgs: [],
        descKey: "r_oom_direct_d",
        descArgs: [],
        fixes: fixes
      });
    }
    if (isHeapOom) {
      const curRam = instSettings.effectiveRamMb || 2048;
      const sysMb = instSettings.systemMemoryMb || 8192;
      const maxSafe = Math.max(4096, sysMb - 1024);
      const step1 = Math.min(maxSafe, curRam < 3072 ? 4096 : curRam + 1024);
      const step2 = Math.min(maxSafe, curRam + 2048);
      const fixes = [];
      if (step1 > curRam) {
        fixes.push({ id: "ram:" + step1, kind: "set_ram", ramMb: step1, style: "primary", labelKey: "fix_ram", labelArgs: [step1] });
      }
      if (step2 > step1) {
        fixes.push({ id: "ram:" + step2, kind: "set_ram", ramMb: step2, style: "sub", labelKey: "fix_ram_high", labelArgs: [step2] });
      }
      const heavyMod = enabledMods.find(m => /distant.?horizons|alexs|physics|create|iris|oculus/i.test(m.id + " " + m.fileName));
      if (heavyMod) {
        fixes.push({ id: "disable:" + heavyMod.fileName, kind: "disable_mod", modFileName: heavyMod.fileName, modName: heavyMod.name, style: "sub", labelKey: "fix_disable_mod", labelArgs: [heavyMod.name] });
      }
      fixes.push({ id: "open_settings:oom", kind: "open_settings", tab: "Settings", style: "sub", labelKey: "btn_open_settings", labelArgs: [] });
      pushCause({
        ruleId: "oom_heap",
        titleKey: "r_oom_heap_t",
        titleArgs: [],
        descKey: "r_oom_heap_d",
        descArgs: [curRam, sysMb],
        fixes: fixes
      });
    }

    // 3. OptiFine incompatibility (HMCL + PCL2 rules)
    if (
      /Invalid Services found OptiFine/i.test(blob) ||
      (/OptiFine/i.test(blob) && /(InvalidLauncherSetupException|Sodium|Iris|SpriteContents|RenderSystem\.getBackendDescription|BakedQuad|ProxyTicketManager|Jade|Performant)/i.test(blob))
    ) {
      const optiMod = enabledMods.find(m => /optifine|optifabric/i.test(m.id + " " + m.fileName));
      const partnerMod = enabledMods.find(m => /sodium|iris|embeddium|rubidium|oculus|jade|twilightforest/i.test(m.id + " " + m.fileName));
      const fixes = [];
      if (optiMod) {
        fixes.push({ id: "disable:" + optiMod.fileName, kind: "disable_mod", modFileName: optiMod.fileName, modName: optiMod.name, style: "primary", labelKey: "fix_disable_mod", labelArgs: [optiMod.name] });
      }
      if (partnerMod) {
        fixes.push({ id: "disable:" + partnerMod.fileName, kind: "disable_mod", modFileName: partnerMod.fileName, modName: partnerMod.name, style: "sub", labelKey: "fix_disable_mod", labelArgs: [partnerMod.name] });
      }
      fixes.push({ id: "open_mods:optifine", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
      pushCause({
        ruleId: "optifine_conflict",
        titleKey: "r_optifine_t",
        titleArgs: [],
        descKey: "r_optifine_d",
        descArgs: [],
        fixes: fixes
      });
    }

    // 4. Explicit Mod Conflicts (Fabric & Forge)
    const conflictMatch = /Found conflicting mods:\s*([A-Za-z0-9_-]+)\s+conflicts with\s+([A-Za-z0-9_-]+)/i.exec(blob)
      || /([A-Za-z0-9_-]+)\s+(?:conflicts|is incompatible) with\s+(?:any version of\s+)?mod\s+'?([A-Za-z0-9_-]+)'?/i.exec(blob)
      || /Mod\s+'[^']+'\s+\(([A-Za-z0-9_-]+)\)[^.\r\n]*conflicts with[^.\r\n]*'([A-Za-z0-9_-]+)'/i.exec(blob);
    if (conflictMatch) {
      const m1 = matchMod(conflictMatch[1], enabledMods);
      const m2 = matchMod(conflictMatch[2], enabledMods);
      const name1 = m1 ? m1.name : conflictMatch[1];
      const name2 = m2 ? m2.name : conflictMatch[2];
      const fixes = [];
      if (m1) fixes.push({ id: "disable:" + m1.fileName, kind: "disable_mod", modFileName: m1.fileName, modName: m1.name, style: "primary", labelKey: "fix_disable_mod", labelArgs: [m1.name] });
      if (m2 && (!m1 || m2.fileName !== m1.fileName)) {
        fixes.push({ id: "disable:" + m2.fileName, kind: "disable_mod", modFileName: m2.fileName, modName: m2.name, style: "sub", labelKey: "fix_disable_mod", labelArgs: [m2.name] });
      }
      fixes.push({ id: "open_mods:conflict", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
      pushCause({
        ruleId: "mod_conflict",
        titleKey: "r_mod_conflict_t",
        titleArgs: [name1, name2],
        descKey: "r_mod_conflict_d",
        descArgs: [],
        fixes: fixes
      });
    } else if (/Incompatible mods found!/i.test(blob)) {
      const suspects = [];
      const pairRe = /Mod\s+'[^']+'\s+\(([A-Za-z0-9_-]+)\)/g;
      let pm;
      while ((pm = pairRe.exec(blob)) !== null && suspects.length < 2) {
        const mod = matchMod(pm[1], enabledMods);
        if (mod && !suspects.some(x => x.fileName === mod.fileName)) suspects.push(mod);
      }
      if (suspects.length >= 2) {
        pushCause({
          ruleId: "mod_conflict",
          titleKey: "r_mod_conflict_t",
          titleArgs: [suspects[0].name, suspects[1].name],
          descKey: "r_mod_conflict_d",
          descArgs: [],
          fixes: [
            { id: "disable:" + suspects[0].fileName, kind: "disable_mod", modFileName: suspects[0].fileName, modName: suspects[0].name, style: "primary", labelKey: "fix_disable_mod", labelArgs: [suspects[0].name] },
            { id: "disable:" + suspects[1].fileName, kind: "disable_mod", modFileName: suspects[1].fileName, modName: suspects[1].name, style: "sub", labelKey: "fix_disable_mod", labelArgs: [suspects[1].name] },
            { id: "open_mods:incomp", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] }
          ]
        });
      }
    }

    // 5. Missing / Incompatible Dependency (Fabric + Forge + NeoForge)
    const depMatch = /Could not find required mod:\s*([A-Za-z0-9_-]+)\s+requires\s+([^\r\n]+)/i.exec(blob)
      || /Mod\s+'([^']+)'\s+\(([A-Za-z0-9_-]+)\)\s+(?:requires|needs)\s+([^\r\n]+)/i.exec(blob)
      || /Missing or unsupported mandatory dependencies:[\s\S]{0,240}?Mod ID:\s*'([^']+)',\s*Requested by:\s*'([^']+)'/i.exec(blob);
    if (depMatch) {
      let srcId = "";
      let depId = "";
      if (/Missing or unsupported/i.test(depMatch[0])) {
        depId = cleanId(depMatch[1]);
        srcId = cleanId(depMatch[2]);
      } else if (depMatch[3]) {
        srcId = cleanId(depMatch[2]);
        depId = cleanId(depMatch[3].replace(/\{|\}|version.*|or later.*|any version.*/gi, ""));
      } else {
        srcId = cleanId(depMatch[1]);
        depId = cleanId(depMatch[2].replace(/\{|\}/g, ""));
      }
      const srcMod = matchMod(srcId, enabledMods);
      const fixes = [];
      if (srcMod) {
        fixes.push({ id: "disable:" + srcMod.fileName, kind: "disable_mod", modFileName: srcMod.fileName, modName: srcMod.name, style: "primary", labelKey: "fix_disable_mod", labelArgs: [srcMod.name] });
      }
      fixes.push({ id: "open_mods:dep", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
      pushCause({
        ruleId: "mod_missing_dep",
        titleKey: "r_mod_missing_t",
        titleArgs: [srcMod ? srcMod.name : (srcId || "mod"), depId || "dependency"],
        descKey: "r_mod_missing_d",
        descArgs: [],
        fixes: fixes
      });
    }

    // 6. Duplicate Mods
    const dupMatch = /DuplicateModsFoundException|Found duplicate mods|Found a duplicate mod\s+([A-Za-z0-9_-]+)/i.exec(blob);
    if (dupMatch) {
      const idCounts = {};
      enabledMods.forEach(m => {
        const k = cleanId(m.id);
        if (k) {
          idCounts[k] = idCounts[k] || [];
          idCounts[k].push(m);
        }
      });
      let dupList = [];
      Object.keys(idCounts).forEach(k => {
        if (idCounts[k].length > 1) dupList = dupList.concat(idCounts[k]);
      });
      const dupLabel = dupList.length > 0 ? dupList[0].id : (dupMatch[1] || "mod");
      const fixes = [];
      for (let d = 1; d < dupList.length && d < 3; d++) {
        fixes.push({ id: "disable:" + dupList[d].fileName, kind: "disable_mod", modFileName: dupList[d].fileName, modName: dupList[d].fileName, style: "primary", labelKey: "fix_disable_mod", labelArgs: [dupList[d].fileName] });
      }
      fixes.push({ id: "open_mods:dup", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
      pushCause({
        ruleId: "duplicate_mod",
        titleKey: "r_mod_dup_t",
        titleArgs: [dupLabel],
        descKey: "r_mod_dup_d",
        descArgs: [],
        fixes: fixes
      });
    }

    // 7. Corrupted Config (NightConfig / TOML / ConfigLoadingException)
    const cfgMatch = /Failed loading config file ([^\r\n]+?) of type [^\r\n]+? for modid ([A-Za-z0-9_-]+)/i.exec(blob);
    const nightCfgMatch = !cfgMatch && /ParsingException:\s*Not enough data available/i.test(blob);
    if (cfgMatch || nightCfgMatch) {
      const rawCfg = cfgMatch ? cfgMatch[1].trim() : "config";
      const cfgModId = cfgMatch ? cfgMatch[2].trim() : "";
      const mod = cfgModId ? matchMod(cfgModId, enabledMods) : null;
      const fixes = [];
      if (cfgMatch) {
        fixes.push({ id: "backup_cfg:" + rawCfg, kind: "backup_config", configRef: rawCfg, style: "primary", labelKey: "fix_backup_config", labelArgs: [rawCfg.replace(/^.*[\\\/]/, "")] });
      }
      if (mod) {
        fixes.push({ id: "disable:" + mod.fileName, kind: "disable_mod", modFileName: mod.fileName, modName: mod.name, style: "sub", labelKey: "fix_disable_mod", labelArgs: [mod.name] });
      }
      fixes.push({ id: "open_cfg", kind: "open_config", style: "sub", labelKey: "btn_open_config", labelArgs: [] });
      pushCause({
        ruleId: "mod_config_corrupt",
        titleKey: "r_mod_config_t",
        titleArgs: [rawCfg.replace(/^.*[\\\/]/, "")],
        descKey: "r_mod_config_d",
        descArgs: [rawCfg],
        fixes: fixes
      });
    }

    // 8. Mixin / Mod Entrypoint / Stacktrace Suspects
    const isMixinOrModCrash = /MixinApplyError|MixinTransformerError|Critical injection failure|LoaderExceptionModCrash|Could not execute entrypoint|ModLoadingException|Failed to create mod instance/i.test(blob);
    const stackSuspects = extractStackSuspects(blob, enabledMods);
    if ((isMixinOrModCrash || stackSuspects.length > 0) && !addedCauseIds["optifine_conflict"] && !addedCauseIds["mod_conflict"]) {
      const suspectText = stackSuspects.length > 0
        ? stackSuspects.slice(0, 2).map(m => m.name).join(", ")
        : "Mod / Mixin";
      const fixes = [];
      for (let i = 0; i < Math.min(stackSuspects.length, 2); i++) {
        const sMod = stackSuspects[i];
        fixes.push({
          id: "disable:" + sMod.fileName,
          kind: "disable_mod",
          modFileName: sMod.fileName,
          modName: sMod.name,
          style: i === 0 ? "primary" : "sub",
          labelKey: "fix_disable_mod",
          labelArgs: [sMod.name]
        });
      }
      fixes.push({ id: "open_mods:mixin", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
      if (crashPath) fixes.push({ id: "open_crash:mixin", kind: "open_crash", style: "sub", labelKey: "btn_open_crash", labelArgs: [] });
      pushCause({
        ruleId: "mixin_mod_crash",
        titleKey: "r_mod_mixin_t",
        titleArgs: [suspectText],
        descKey: "r_mod_mixin_d",
        descArgs: [],
        fixes: fixes
      });
    }

    // 9. OpenGL / GLFW / Native GPU / Overlay crash (-1073740791)
    if (
      /GLFW error 65542|WGL:\s*The driver does not appear to support OpenGL|Pixel format not accelerated|Couldn't set pixel format|Failed to initialize OpenGL|1282:\s*Invalid operation|RivaTuner Statistics Server|EXCEPTION_ACCESS_VIOLATION[\s\S]{0,400}\[(?:ig|atio|nvoglv)/i.test(blob) ||
      exitCode === -1073740791
    ) {
      const shaderMod = enabledMods.find(m => /iris|oculus|optifine/i.test(m.id + " " + m.fileName));
      const fixes = [];
      if (shaderMod) {
        fixes.push({ id: "disable:" + shaderMod.fileName, kind: "disable_mod", modFileName: shaderMod.fileName, modName: shaderMod.name, style: "primary", labelKey: "fix_disable_mod", labelArgs: [shaderMod.name] });
      }
      fixes.push({ id: "open_logs:gl", kind: "open_logs", style: "sub", labelKey: "btn_open_logs", labelArgs: [] });
      pushCause({
        ruleId: "gl_driver",
        titleKey: "r_gl_driver_t",
        titleArgs: [],
        descKey: "r_gl_driver_d",
        descArgs: [],
        fixes: fixes
      });
    }

    // 10. Generic fallback when exitCode !== 0 and no rule matched
    if (causes.length === 0 && (exitCode !== 0 || /FATAL|Exception/i.test(blob))) {
      const fallbackFixes = [];
      if (crashPath) fallbackFixes.push({ id: "open_crash:fb", kind: "open_crash", style: "sub", labelKey: "btn_open_crash", labelArgs: [] });
      fallbackFixes.push({ id: "open_logs:fb", kind: "open_logs", style: "sub", labelKey: "btn_open_logs", labelArgs: [] });
      fallbackFixes.push({ id: "open_mods:fb", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
      pushCause({
        ruleId: "unknown_crash",
        titleKey: "r_unknown_t",
        titleArgs: [exitCode],
        descKey: "r_unknown_d",
        descArgs: [],
        fixes: fallbackFixes
      });
    }

    return {
      instanceId: inst.id,
      instanceName: inst.name,
      instanceVersion: inst.version,
      loaderType: inst.loaderType,
      exitCode: exitCode,
      analyzedAt: new Date().toLocaleTimeString(),
      crashReportPath: crashPath,
      latestLogPath: latestPath,
      jvmErrorLogPath: jvmErrPath,
      causes: causes,
      keyLines: extractKeyLines(blob),
      appliedFixes: [],
      toggledMods: {}
    };
  }

  function applyFix(report, fix) {
    const inst = api.instances.getById(report.instanceId);
    if (!inst) {
      api.ui.showToast(t("no_profile"));
      return;
    }

    if (fix.kind === "set_ram") {
      api.instances.updateSettings(inst.id, { ramMb: fix.ramMb })
        .then(ok => {
          if (ok) {
            recordApplied(report, fix.id, t("toast_fix_ram", fix.ramMb, inst.name));
            api.ui.showToast(t("toast_fix_ram", fix.ramMb, inst.name));
          }
        })
        .catch(err => api.ui.showToast(t("toast_fix_failed", err)));
      return;
    }

    if (fix.kind === "reset_java") {
      api.instances.updateSettings(inst.id, { resetJavaToRecommended: true })
        .then(ok => {
          if (ok) {
            recordApplied(report, fix.id, t("toast_fix_java", inst.name));
            api.ui.showToast(t("toast_fix_java", inst.name));
          }
        })
        .catch(err => api.ui.showToast(t("toast_fix_failed", err)));
      return;
    }

    if (fix.kind === "remove_jvm_flag") {
      api.instances.updateSettings(inst.id, { removeJvmArgTokens: [fix.flag] })
        .then(ok => {
          if (ok) {
            recordApplied(report, fix.id, t("toast_fix_jvm", inst.name));
            api.ui.showToast(t("toast_fix_jvm", inst.name));
          }
        })
        .catch(err => api.ui.showToast(t("toast_fix_failed", err)));
      return;
    }

    if (fix.kind === "clear_jvm_args") {
      api.instances.updateSettings(inst.id, { clearInstanceJvmArgs: true })
        .then(ok => {
          if (ok) {
            recordApplied(report, fix.id, t("toast_fix_jvm", inst.name));
            api.ui.showToast(t("toast_fix_jvm", inst.name));
          }
        })
        .catch(err => api.ui.showToast(t("toast_fix_failed", err)));
      return;
    }

    if (fix.kind === "disable_mod") {
      const currentlyDisabled = Boolean(report.toggledMods[fix.modFileName]);
      const targetEnabled = currentlyDisabled;
      api.instances.setModEnabled(inst.id, fix.modFileName, targetEnabled)
        .then(ok => {
          if (ok) {
            report.toggledMods[fix.modFileName] = !currentlyDisabled;
            const msg = targetEnabled
              ? t("toast_fix_mod_on", fix.modName || fix.modFileName)
              : t("toast_fix_mod_off", fix.modName || fix.modFileName);
            recordApplied(report, fix.id, msg);
            api.ui.showToast(msg);
          }
        })
        .catch(err => api.ui.showToast(t("toast_fix_failed", err)));
      return;
    }

    if (fix.kind === "backup_config") {
      try {
        const cleanRef = String(fix.configRef || "").replace(/^[\\\/]+/, "");
        const baseName = cleanRef.replace(/^.*[\\\/]/, "");
        const candidates = [
          api.fs.join(inst.path, cleanRef),
          api.fs.join(inst.path, "config", cleanRef),
          api.fs.join(inst.path, "config", baseName),
          cleanRef
        ];
        let target = "";
        for (let i = 0; i < candidates.length; i++) {
          try {
            if (candidates[i] && api.fs.exists(candidates[i])) {
              target = candidates[i];
              break;
            }
          } catch (ignored) { /* skip unrooted or out-of-scope candidate */ }
        }
        if (!target) {
          api.instances.openFolder(inst.id, "config");
          return;
        }
        const bak = target + ".bak";
        api.fs.move(target, bak, true);
        recordApplied(report, fix.id, t("toast_fix_config", bak.replace(/^.*[\\\/]/, "")));
        api.ui.showToast(t("toast_fix_config", bak.replace(/^.*[\\\/]/, "")));
      } catch (err) {
        api.ui.showToast(t("toast_fix_failed", err));
      }
      return;
    }

    if (fix.kind === "open_mods") {
      api.instances.openSettings(inst.id, "Mods");
      return;
    }
    if (fix.kind === "open_settings") {
      api.instances.openSettings(inst.id, fix.tab || "Settings");
      return;
    }
    if (fix.kind === "open_logs") {
      api.instances.openSettings(inst.id, "Logs");
      return;
    }
    if (fix.kind === "open_crash") {
      api.instances.openFolder(inst.id, "crash-reports");
      return;
    }
    if (fix.kind === "open_config") {
      api.instances.openFolder(inst.id, "config");
    }
  }

  function recordApplied(report, fixId, text) {
    if (!report.appliedFixes.some(x => x.id === fixId && x.text === text)) {
      report.appliedFixes.push({ id: fixId, text: text });
    }
    redrawAll();
  }

  function formatCauseText(key, args) {
    const fnArgs = [key].concat(args || []);
    return t.apply(null, fnArgs);
  }

  function buildSummaryText(report) {
    const lines = [
      report.instanceName + " (" + report.instanceVersion + " " + report.loaderType + ") | " + t("badge_exit", report.exitCode),
      ""
    ];
    report.causes.forEach((c, idx) => {
      lines.push((idx + 1) + ". " + formatCauseText(c.titleKey, c.titleArgs));
      lines.push("   " + formatCauseText(c.descKey, c.descArgs));
    });
    if (report.keyLines.length > 0) {
      lines.push("", "--- Key Lines ---");
      report.keyLines.forEach(l => lines.push(l));
    }
    return lines.join("\n");
  }

  function renderReportBlocks(report, scopedInstance) {
    if (!report) {
      return [
        { type: "heading", text: t("nav_title"), subtitle: t("heading_sub") },
        {
          type: "card",
          title: t("empty_title"),
          children: [
            { type: "text", text: t("empty_desc"), muted: true },
            {
              type: "row",
              spacing: 8,
              children: [
                {
                  type: "button",
                  text: scopedInstance ? t("btn_scan_this") : t("btn_scan_selected"),
                  style: "primary",
                  onClick: () => runManualScan(scopedInstance ? scopedInstance.id : null)
                }
              ]
            }
          ]
        }
      ];
    }

    const blocks = [
      {
        type: "heading",
        text: scopedInstance ? t("tab_title") : (t("nav_title") + " - " + report.instanceName),
        subtitle: report.instanceName + " (" + report.instanceVersion + " " + report.loaderType + ") - " + report.analyzedAt
      },
      {
        type: "row",
        spacing: 8,
        children: [
          {
            type: "badge",
            text: report.causes.length > 0 ? t("badge_exit", report.exitCode) : t("badge_no_errors"),
            tone: report.causes.length > 0 ? "danger" : "accent"
          },
          {
            type: "button",
            text: t("btn_scan_this"),
            style: "sub",
            onClick: () => runManualScan(report.instanceId)
          },
          {
            type: "button",
            text: t("btn_launch_again"),
            style: "primary",
            onClick: () => api.launch.start(report.instanceId)
          },
          {
            type: "button",
            text: t("btn_copy_summary"),
            style: "sub",
            onClick: () => {
              api.ui.copyText(buildSummaryText(report));
              api.ui.showToast(t("toast_copied"));
            }
          }
        ]
      }
    ];

    if (report.causes.length === 0) {
      blocks.push({
        type: "card",
        title: t("badge_no_errors"),
        children: [{ type: "text", text: t("no_causes_desc"), muted: true }]
      });
    } else {
      const causeCards = [];
      report.causes.forEach(c => {
        const fixButtons = (c.fixes || []).map(fix => {
          let label = formatCauseText(fix.labelKey, fix.labelArgs);
          if (fix.kind === "disable_mod" && report.toggledMods[fix.modFileName]) {
            label = t("fix_enable_mod", fix.modName || fix.modFileName);
          }
          return {
            type: "button",
            text: label,
            style: fix.style || "sub",
            onClick: () => applyFix(report, fix)
          };
        });

        causeCards.push({
          type: "card",
          title: formatCauseText(c.titleKey, c.titleArgs),
          children: [
            { type: "text", text: formatCauseText(c.descKey, c.descArgs), muted: true },
            { type: "row", spacing: 8, children: fixButtons }
          ]
        });
      });

      blocks.push({ type: "heading", text: t("card_causes") });
      causeCards.forEach(card => blocks.push(card));
    }

    if (report.appliedFixes.length > 0) {
      blocks.push({
        type: "card",
        title: t("card_applied"),
        children: [
          {
            type: "list",
            items: report.appliedFixes.map(a => ({ title: a.text, rightText: t("applied_note") }))
          }
        ]
      });
    }

    if (report.keyLines.length > 0) {
      blocks.push({
        type: "card",
        title: t("card_evidence"),
        children: [{ type: "text", text: report.keyLines.join("\n"), muted: true }]
      });
    }

    return blocks;
  }

  function persistReport(report) {
    if (!api.config.get("saveHistory", true) || !report) return;
    try {
      const p = api.fs.join(api.fs.dataDir(), "report-" + report.instanceId + ".json");
      api.fs.writeText(p, JSON.stringify(report, null, 2));
    } catch (e) {
      api.log.warn("Crash Doctor save skipped: " + e);
    }
  }

  function loadStoredReport(instanceId) {
    if (reportsByInstance[instanceId]) return reportsByInstance[instanceId];
    try {
      const p = api.fs.join(api.fs.dataDir(), "report-" + instanceId + ".json");
      if (api.fs.exists(p)) {
        const parsed = JSON.parse(api.fs.readText(p));
        if (parsed && parsed.instanceId) {
          parsed.appliedFixes = parsed.appliedFixes || [];
          parsed.toggledMods = parsed.toggledMods || {};
          reportsByInstance[instanceId] = parsed;
          return parsed;
        }
      }
    } catch (e) { /* ignore stale file */ }
    return null;
  }

  function runManualScan(instanceId) {
    const inst = instanceId ? api.instances.getById(instanceId) : api.instances.getSelected();
    if (!inst) {
      api.ui.showToast(t("no_profile"));
      return;
    }

    const report = analyzeCrash({
      instance: inst,
      exitCode: 1,
      crashReportPath: findLatestCrashFile(inst.path),
      latestLogPath: api.fs.join(inst.path, "logs", "latest.log"),
      tailLogs: []
    });

    if (report.causes.length === 0 && !report.crashReportPath && report.keyLines.length === 0) {
      api.ui.showToast(t("toast_scanned_clean", inst.name));
      return;
    }

    reportsByInstance[inst.id] = report;
    lastGlobalReport = report;
    persistReport(report);
    redrawAll();

    if (report.causes.length > 0) {
      const first = report.causes[0];
      api.ui.showToast(t("toast_crash_found", inst.name, formatCauseText(first.titleKey, first.titleArgs)));
    }
  }

  function redrawAll() {
    if (sidebarHandle) {
      sidebarHandle.setTitle(t("nav_title"));
      const sel = api.instances.getSelected();
      const rep = lastGlobalReport || (sel ? loadStoredReport(sel.id) : null);
      sidebarHandle.update(renderReportBlocks(rep, null));
    }
    Object.keys(tabHandlesByInstance).forEach(instId => {
      const h = tabHandlesByInstance[instId];
      if (!h) return;
      h.setTitle(t("tab_title"));
      const inst = api.instances.getById(instId);
      h.update(renderReportBlocks(loadStoredReport(instId), inst));
    });
  }

  const iconSvg = "M19 8h-1.81c-.45-.78-1.07-1.45-1.82-1.96l.93-.93c.39-.39.39-1.02 0-1.41-.39-.39-1.02-.39-1.41 0l-1.47 1.47C12.96 5.06 12.49 5 12 5s-.96.06-1.41.17L9.11 3.7c-.39-.39-1.02-.39-1.41 0-.39.39-.39 1.02 0 1.41l.92.93C7.88 6.55 7.26 7.22 6.81 8H5c-.55 0-1 .45-1 1s.45 1 1 1h1.09c-.05.33-.09.66-.09 1v1H5c-.55 0-1 .45-1 1s.45 1 1 1h1v1c0 .34.04.67.09 1H5c-.55 0-1 .45-1 1s.45 1 1 1h1.81c1.04 1.79 2.97 3 5.19 3s4.15-1.21 5.19-3H19c.55 0 1-.45 1-1s-.45-1-1-1h-1.09c.05-.33.09-.66.09-1v-1h1c.55 0 1-.45 1-1s-.45-1-1-1h-1v-1c0-.34-.04-.67-.09-1H19c.55 0 1-.45 1-1s-.45-1-1-1z";

  sidebarHandle = api.ui.addSidebarPage({
    id: "crash-doctor-sidebar",
    title: t("nav_title"),
    iconSvg: iconSvg,
    order: 210,
    render: () => {
      const sel = api.instances.getSelected();
      const rep = lastGlobalReport || (sel ? loadStoredReport(sel.id) : null);
      return renderReportBlocks(rep, null);
    }
  });

  api.ui.addInstanceTab({
    id: "crash-doctor-tab",
    title: t("tab_title"),
    iconSvg: iconSvg,
    order: 210,
    render: (instance, ctx) => {
      tabHandlesByInstance[instance.id] = ctx;
      const rep = loadStoredReport(instance.id);
      return renderReportBlocks(rep, instance);
    }
  });

  api.onGameExited((instance, exitCode, details) => {
    const d = details || {};
    const hasCrashSignals = exitCode !== 0 || Boolean(d.crashReportPath) || Boolean(d.jvmErrorLogPath);
    if (!hasCrashSignals) return;

    const report = analyzeCrash({
      instance: instance,
      exitCode: exitCode,
      crashReportPath: d.crashReportPath || findLatestCrashFile(instance.path),
      latestLogPath: d.latestLogPath || api.fs.join(instance.path, "logs", "latest.log"),
      jvmErrorLogPath: d.jvmErrorLogPath || null,
      tailLogs: d.tailLogs || []
    });

    reportsByInstance[instance.id] = report;
    lastGlobalReport = report;
    persistReport(report);
    redrawAll();

    if (api.config.get("autoToastOnCrash", true) && report.causes.length > 0) {
      const top = report.causes[0];
      api.ui.showToast(t("toast_crash_found", instance.name, formatCauseText(top.titleKey, top.titleArgs)));
    }
  });

  api.onInstanceSelected((inst) => {
    if (inst && !lastGlobalReport) {
      redrawAll();
    }
  });

  api.onLanguageChanged((lang) => {
    currentLang = normalizeLang(lang);
    redrawAll();
  });

  // Expose helper for programmatic tests / profile context action
  api.registerProfileAction({
    id: "crash-doctor-scan",
    title: t("btn_scan_this"),
    run: (inst) => runManualScan(inst ? inst.id : null)
  });
}
