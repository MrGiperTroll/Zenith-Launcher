# ZenithLauncher Plugin API — Полная спецификация для ИИ-агентов и разработчиков

> **ДИРЕКТИВА ДЛЯ ИИ-АГЕНТОВ:**  
> Этот документ — **полный, самодостаточный и точный контракт** Plugin API лаунчера **ZenithLauncher**.  
> Все имена пространств имён, методов, параметров, свойств DTO, прав доступа, UI-блоков, ограничений песочницы и токенов темы сверены с реальным рантаймом лаунчера (`JsPluginRuntime`, `DotNetPluginRuntime`, `PluginHostBridge`, `ZenithLauncher.PluginApi`).  
> Пишите `.js` и `.dll` плагины строго по этому документу **без попыток угадывать недокументированные API** и **без необходимости читать исходники лаунчера**.

---

## 1. Обзор, размещение и жизненный цикл плагинов

### 1.1. Где лаунчер ищет плагины
- Корневая директория плагинов: **`%AppData%\.zenith\plugins\`** (внутри лаунчера доступна через `host.PluginsDirectory` / `api.launcher.pluginsDir`).
- Данные конкретного плагина: **`%AppData%\.zenith\plugins_data\<pluginId>\`** (`host.GetPluginDataDir(id)` / `api.fs.dataDir()`).
- Порядок сканирования (`PluginManager.DiscoverPluginFiles`):
  1. **Корень `plugins\`**: все файлы `*.js` и `*.dll`.
  2. **Подпапки первого уровня `plugins\<subdir>\`**: главная точка входа `.NET`-плагина `*.dll` (для многофайловых `.NET`-плагинов со своими библиотеками). Самодостаточные `.js`-плагины размещаются в корне `plugins\`.
  3. **Обновление встроенных плагинов (`SeedBundledPlugins`)**: при обновлении лаунчера встроенные плагины автоматически обновляются поверх старой версии на диске (если их новая `version` строго больше текущей), требуя повторного подтверждения доверия при смене хэша или появлении новых прав; удалённые пользователем встроенные плагины повторно не создаются.
  4. **Вспомогательные файлы игнорируются автоматически**:
     - `PLUGINS_AI_GUIDE.md` и любые `.md` файлы **никогда** не загружаются как плагины;
     - побочные зависимости `.dll` в `plugins\` и в подпапках `plugins\<subdir>\` (например, `Newtonsoft.Json.dll`) **автоматически пропускаются** пассивным чтением PE-метаданных (проверяется ссылка на `ZenithLauncher.PluginApi`, наличие `[ZenithPlugin]` / реализации `IZenithPlugin` или парный манифест `<AssemblyName>.plugin.json`) и не создают «сломанных» карточек в UI.

### 1.2. Модель доверия (Trust) и состояния
1. После добавления файла лаунчер извлекает метаданные **статически (без исполнения кода)** (AST-парсер для `.js`, пассивный `MetadataReader` + `<name>.plugin.json` для `.dll`).
2. Новый или изменённый (по SHA-256) плагин переходит в статус `NeedsTrustConfirmation`, пока пользователь не нажмёт **«Подтвердить»** в UI лаунчера (с просмотром запрашиваемых `permissions`).
3. После включения плагин загружается, применяются значения настроек по умолчанию (`SettingsSchema`), создаются UI-слоты, а плагин подписывается на события.
4. При выключении (`Disabled`), удалении или перезагрузке (`ReloadPlugins`) лаунчер запускает детерминированный откат **`PluginLifecycleScope`** строго до `Dispose()` / выгрузки сборки:
   - отменяет `host.LifetimeToken` и все таймеры плагина;
   - закрывает все активные и очередные модальные окна плагина (`PluginModalCoordinator`);
   - откатывает все визуальные патчи (`VisualPatchDescriptor`) и перехватчики экранов (`IScreenInterceptor`), восстанавливая исходные view;
   - откатывает все переопределённые кисти темы, инъекции `Style` и `ResourceDictionary` (с сохранением базовых значений текущей темы хоста);
   - удаляет все UI-слоты (`SidebarPages`, `HomeWidgets`, `InstanceTabs`, `InstanceActions`, `Overlays`, `ProfileMenuItems`) и сбрасывает Discord Rich Presence override (`ClearDiscordOverride`);
   - вызывает зарегистрированные `IDisposable`, а затем `Dispose()` и `AssemblyLoadContext.Unload()` для `.dll`-плагинов.

---

## 2. JavaScript-плагины (`.js`, песочница Jint)

### 2.1. Среда выполнения и жёсткие лимиты
JS-плагины выполняются в изолированном движке **Jint (ES2022+)**.
- **Лимиты безопасности и ресурсов**:
  - `Interop.Enabled = false` — прямой доступ к .NET (`System.*`) запрещён;
  - Лимит памяти движка: **64 МБ** (`64 * 1024 * 1024` байт);
  - Таймаут одного вызова / скрипта: **5 секунд**;
  - Лимит инструкций на вызов: **500 000** (`MaxStatements`);
  - Глубина рекурсии: **64**;
  - Таймаут регулярных выражений: **1 секунда**.
- **Чего НЕТ в песочнице** (нельзя использовать!):
  - НЕТ браузерных/Node.js глобалов: `window`, `document`, `fetch`, `XMLHttpRequest`, `require()`, `process`, `Buffer`, глобальных `setTimeout`/`setInterval`/`console`.
  - Вместо них используйте только методы объекта `api`, переданного в `register(api)`: `api.http.*`, `api.timers.*`, `api.fs.*`, `api.log.*`, `api.ui.*`.
  - Импорты `import ... from '...'` внутри `.js` между файлами не поддерживаются (каждый `.js`-файл самодостаточен).

### 2.2. Формат экспорта `.js` плагина
Поддерживаются именованные ES-экспорты, `export default` или глобальные объявления (для совместимости):

```js
export const manifest = {
  id: "my-plugin-id",
  name: "My Plugin",
  version: "1.0.0",
  author: "AuthorName",
  description: "Короткое описание назначения плагина.",
  permissions: ["network", "fs.instances"] // только реально нужные права
};

export const settings = [
  {
    key: "enabledFeature",
    type: "bool",
    title: "Включить функцию",
    description: "Пояснение под переключателем",
    default: true // допускаются ключи default и defaultValue
  },
  {
    key: "serverHost",
    type: "string",
    title: "Адрес сервера",
    default: "play.example.net"
  },
  {
    key: "refreshSec",
    type: "number",
    title: "Интервал обновления (сек)",
    default: 30,
    min: 5,
    max: 300,
    step: 5
  },
  {
    key: "mode",
    type: "select",
    title: "Режим",
    options: ["fast", "balanced", "strict"],
    default: "balanced"
  },
  {
    key: "resetBtn",
    type: "button",
    title: "Сбросить кэш",
    buttonText: "Сбросить"
  }
];

export function register(api) {
  // Инициализация плагина, регистрация UI-слотов и хуков
}
```

Допустим и вариант `export default { manifest, settings, register(api) { ... } }`.

### 2.3. Система прав (`permissions`)
Права указываются в `manifest.permissions` (без регистра, нормализуются в lowercase):

| Право | Что разрешает в `.js` плагинах |
|---|---|
| *(без прав)* | `api.config.*`, `api.launcher.*`, `api.instances.list/getSelected/getById/getMods/getSettings/openSettings`, `api.launch.start/kill`, `api.discord.*`, `api.account.getActive`, `api.ui.*`, `api.timers.*`, `api.log.*`, `api.fs.*` **строго внутри `api.fs.dataDir()`**, все события `api.on*`. |
| `"network"` | `api.http.get`, `api.http.postJson`, `api.http.request`, `api.http.download`, `api.minecraft.pingServer`. Разрешены только `http://` и `https://` URL (приватные/link-local/metadata IP и HTTPS->HTTP редиректы блокируются, cross-origin редиректы снимают `Authorization`/`Cookie`/`x-api-key`, `UseCookies = false`; pingServer — TCP/MC SLP на указанный host/port). Лимит текстового ответа — 2 МБ, `download` — 256 МБ. |
| `"fs.instances"` | Чтение, запись, удаление, перемещение, копирование, распаковка (`api.fs.*`, `api.http.download`) внутри директорий сборок (`%AppData%\.zenith\instances` и кастомных путей `inst.path`), а также `api.instances.openFolder(...)`, `api.instances.updateSettings(...)` и `api.instances.setModEnabled(...)`. |
| `"fs.full"` | Доступ через `api.fs.*` и `api.http.download` к любым путям ФС за пределами `dataDir()` и `instances`. |
| `"jvm.advanced"` | Разрешает менять `javaMode`/`customJavaPath` через `api.instances.updateSettings` (путь дополнительно валидируется строго на локальный существующий `java.exe`/`javaw.exe`, без UNC/device-путей), а также в `onBeforeGameLaunch` добавлять потенциально опасные JVM-флаги (`-javaagent`, `-agentlib`, `-agentpath`, `-xx:onerror`, `-xx:onoutofmemoryerror`, `-xbootclasspath`, `@argfile`, `-xx:flags=`, `-xx:compilecommandfile=`, `-xx:errorfile=`, `-xx:heapdumppath`, `-xx:+heapdumponoutofmemoryerror`, `-xx:logfile`, `-djava.library.path`, `-dorg.lwjgl.librarypath`, `-djava.system.class.loader`, `-djavax.net.ssl.truststore`, `-djava.security.*`), опасные игровые аргументы (`--gameDir`, `--assetsDir`, `--accessToken`, `--userProperties`, `--tweakClass`, `--clientId`, `--xuid`, `--uuid`) и критические переменные окружения (`JAVA_TOOL_OPTIONS`, `_JAVA_OPTIONS`, `JDK_JAVA_OPTIONS`, `LD_PRELOAD`, `LD_LIBRARY_PATH`, `DYLD_INSERT_LIBRARIES`, `PATH`, `PATHEXT`, `COMSPEC`, `WINDIR`, `SYSTEMROOT`, `APPDATA`, `LOCALAPPDATA`, `USERPROFILE`, `HOME`, `JAVA_HOME`, `JRE_HOME`, `JDK_HOME`, `TEMP`, `TMP`, `TMPDIR`, `COR_ENABLE_PROFILING`, `COR_PROFILER`, `CORECLR_ENABLE_PROFILING`, `CORECLR_PROFILER`, `DOTNET_STARTUP_HOOKS`). |
| `"accounts.manage"` | `api.accounts.list()`, `api.accounts.addOffline(username)`, `api.accounts.setActive(idOrUsername)`, `api.accounts.removeOffline(idOrUsername)`. |

**Неприкосновенные пути (заблокированы ВСЕГДА для `.js` плагинов даже с `fs.full`)**:
- `accounts.json` (`ZenithPaths.AccountsFilePath`) и резервные копии защищённых файлов рядом с оригиналами (например, `accounts.json.<id>.bak`).
- `plugins_state.json` (`ZenithPaths.PluginsStateFilePath`)
- `PLUGINS_AI_GUIDE.md`, корень `plugins/`, чужие папки плагинов и любые исполняемые/конфигурационные артефакты плагинов (`.dll`, `.deps.json`, `.runtimeconfig.json`, `.plugin.json`, `.js`, `.mjs`, `.cjs`, `.pdb`, `.exe`, `.so`, `.dylib`) при записи/перемещении/удалении/распаковке.
- NTFS ADS (`:` / `::$DATA`), raw device-пути (`\\.\`), сегменты с хвостовыми точками/пробелами, цепочки > 8 reparse-point переходов, а также любые операции над родительскими каталогами (например, `copyDir`/`zipDir`/`move`/`deleteDir`), содержащими защищённые файлы, или дочерними симлинками/junction, ведущими на них, немедленно отклоняются `UnauthorizedAccessException`.

---

## 3. Полный справочник JS API (`api.*`)

### 3.1. Общие структуры данных (JS-объекты)

**`InstanceObject`** (возвращается из `instances.list()`, `instances.getSelected()`, `instances.getById()`, передаётся в события и `isVisible`/`run`):
```ts
{
  id: string,
  name: string,
  version: string,        // например "1.21.1"
  loaderType: string,     // "Vanilla" | "Fabric" | "Forge" | "NeoForge" | "Quilt"
  loaderVersion: string,
  path: string,           // абсолютный путь к корневой папке сборки
  group: string,
  isRunning: boolean
}
```

**`ModInfo`** (возвращается массивом из `api.instances.getMods(instanceId)`):
```ts
{
  fileName: string,   // например "sodium-fabric-0.6.0.jar" или "mod.jar.disabled"
  id: string,         // modId из fabric.mod.json / mods.toml / mcmod.info / plugin.yml (или имя файла)
  name: string,       // человекочитаемое имя мода
  version: string,
  isEnabled: boolean  // false, если файл оканчивается на ".disabled"
}
```

### 3.2. `api.config` — настройки и состояние плагина
Сохраняются автоматически в `%AppData%\.zenith\plugins_data\<pluginId>\config.json`:
- `api.config.get(key, defaultValue?)` -> значение (примитив/массив/объект) или `defaultValue` (или `undefined`).
- `api.config.set(key, value)` -> `void`. Сохраняет на диск и обновляет привязанный контрол в карточке плагина.
- `api.config.getAll()` -> `{ [key]: value }`.

### 3.3. `api.launcher`, `api.instances` (алиас `api.profiles`)
- `api.launcher.version` -> `string` (версия лаунчера).
- `api.launcher.pluginsDir` -> `string` (путь к папке `plugins`).
- `api.launcher.getLanguage()` -> `string` (текущий код языка интерфейса: `"ru"`, `"en"`, `"uk"`, `"de"`, `"fr"`, `"tr"`).
- `api.launcher.getInstances()`, `api.launcher.getSelectedInstance()`, `api.launcher.getInstance(id)`, `api.launcher.getActiveAccount()`.
- `api.instances.list()` / `api.profiles.list()` -> `InstanceObject[]`.
- `api.instances.getSelected()` / `api.profiles.getSelected()` -> `InstanceObject | null`.
- `api.instances.getById(instanceId)` / `api.profiles.getById(instanceId)` -> `InstanceObject | null`.
- `api.instances.openFolder(instanceId, subfolder?)` *(требует `fs.instances`)* -> открывает папку сборки (или подпапку, например `"mods"`, `"crash-reports"`, `"logs"`) в проводнике ОС.
- `api.instances.getMods(instanceId)` *(без повышенных прав)* -> `ModInfo[]`. Сканирует папку `mods/` выбранного инстанса через `ModMetaReader`.
- `api.instances.getSettings(instanceId)` *(без повышенных прав)* -> `InstanceSettingsObject | null`:
  ```ts
  {
    instanceId: string,
    gameVersion: string,
    loaderType: string,
    loaderVersion: string,
    effectiveRamMb: number,
    instanceRamMb: number | null,
    globalRamMb: number,
    minRamMb: number,
    javaMode: string,
    customJavaPath: string,
    effectiveJvmArgs: string,
    instanceJvmArgs: string | null,
    systemMemoryMb: number
  }
  ```
- `api.instances.updateSettings(instanceId, patch)` *(требует `fs.instances`; `jvm.advanced` для `javaMode`/`customJavaPath` и `-javaagent`/`-agentlib`/`-agentpath`/`-XX:OnError`/`-Xbootclasspath`)* -> `Promise<boolean>`. Принимает:
  - `{ gameVersion?, loaderType?, loaderVersion?, javaMode?, customJavaPath?, minRamMb?, ramMb?, jvmArgs?, resetJavaToRecommended?, clearInstanceJvmArgs?, removeJvmArgTokens? }`
  - `loaderType`: нормализуется к каноническим значениям (`Vanilla`, `Fabric`, `Quilt`, `OptiFine`, `Forge`, `NeoForge`).
  - `javaMode` и `customJavaPath`: требуют право `jvm.advanced` и изменяются **только если переданы явно**; `customJavaPath` строго валидируется на существующий `java.exe`/`javaw.exe`.
  - `jvmArgs`: если у плагина нет `jvm.advanced`, опасные флаги фильтруются автоматически с записью в журнал аудита.
  - `ramMb` / `minRamMb`: безопасно ограничиваются системной памятью;
  - `resetJavaToRecommended: true`: сбрасывает `CustomJavaPath` и переключает `JavaMode` на `"Recommended"` **только при явном действии пользователя**;
  - `clearInstanceJvmArgs: true` / `removeJvmArgTokens: string[]`: удаляет проблемные флаги JVM у сборки.
- `api.instances.setModEnabled(instanceId, modFileName, enabled)` *(требует `fs.instances`)* -> `Promise<boolean>`. Переключает `<mod>.jar` <-> `<mod>.jar.disabled` строго внутри `<instance.path>\mods\`.
- `api.instances.openSettings(instanceId, tab?)` *(без повышенных прав)* -> открывает окно/страницу редактирования профиля на указанной вкладке (`"Overview"`, `"Mods"`, `"Settings"`, `"Logs"`, `"Worlds"`, `"Servers"` и т.д.).
- `api.instances.openFile(instanceId, relativePath)` *(требует `fs.instances`)* -> `boolean`. Безопасно открывает файл **только внутри каталога сборки** с защитой от path traversal (`..`), выхода симлинков и строгим белым списком расширений: **`.log`, `.txt`, `.json`, `.toml`**. Возвращает `false`, если файл отсутствует.
- `api.instances.auditMods(instanceId)` *(требует `fs.instances`; также доступно через алиас `api.profiles.auditMods(instanceId)`)* -> `ModCompatibilityReport | null`. Сканирует включённые `.jar` в `mods/` через `ModCompatibilityAuditService`, различая поломку отдельных модов и несовпадение версии/лоадера всей сборки (`dominantLoader`, `dominantLoaderShare`, `dominantMinecraftVersion`, `dominantVersionShare`, `isWholeModpackMismatch`, `issues[]`).
  - Каждый элемент `issues[]` имеет поля: `fileName`, `conflictingFileName` *(nullable `string` — имя `.jar`-файла конфликтующего целевого мода при `kind === "IncompatibleModConflict"`, например при `fabric.mod.json` `"breaks"`)*, `modId`, `modName`, `installedVersion`, `kind`, `reason`, `detectedLoaders[]`, `expectedMinecraftRanges[]`, `requiredModId`, `requiredVersionRange`.

### 3.4. `api.launch` — запуск и остановка сборок
Полноценный запуск через `LaunchViewModel` / `LaunchService` с сохранением всех проверок и приоритета выбранной пользователем Java:
- `api.launch.start(instanceId, options?)` -> `Promise<boolean>` (`true`, если процесс игры стартовал):
  - `options` *(опционально)*:
    ```ts
    {
      quickPlayServer?: string,          // например "mc.hypixel.net" или "play.example.net:25565"
      extraGameArgs?: string[] | string  // дополнительные аргументы игры
    }
    ```
  - **QuickPlay**: для Minecraft `>= 1.20` (включая `26.x+`) автоматически добавляет `--quickPlayMultiplayer "<server>"`; для старых версий (`< 1.20`) автоматически преобразует в `--server <host> --port <port>`.
- `api.launch.kill(instanceId)` -> `boolean` (`true`, если активный процесс игры найден и остановлен).

### 3.5. `api.discord` — управление Discord Rich Presence
- `api.discord.setOverride({ details?, state? })` или `api.discord.setOverride(details, state)` -> `void`. Переопределяет строки статуса Discord RPC пока плагин активен и не вызван `clearOverride()`.
- `api.discord.clearOverride()` -> `void`. Возвращает стандартный статус лаунчера (включая текущий запущенный профиль, если игра идёт). При выгрузке/выключении/удалении плагина сбрасывается автоматически.

### 3.6. `api.account` и `api.accounts`
- `api.account.getActive()` -> `{ username: string, accountType: string } | null` (токены и секреты никогда не отдаются плагинам).
- `api.accounts` *(требует `accounts.manage`)*:
  - `list()` -> `[{ id, username, accountType, isActive }]`
  - `addOffline(username)` -> `{ id, username, accountType, isActive }`
  - `setActive(idOrUsername)` -> `boolean`
  - `removeOffline(idOrUsername)` -> `boolean` (удаляет только offline-аккаунты)

### 3.7. `api.http` *(требует `network`)*
Ограничение на протокол: только `http://` и `https://`. Лимит текстового ответа: **2 МБ**.
- **Рекомендуемый неблокирующий метод**:  
  `api.http.request(optionsOrUrl, callback?)` -> `Promise<{ ok: boolean, status: number, body: string }>`
  - `optionsOrUrl`: строка URL либо объект:
    ```ts
    {
      url: string,
      method?: "GET" | "POST" | "PUT" | "PATCH" | "DELETE" | "HEAD", // по умолчанию "GET"
      headers?: { [name: string]: string },
      body?: string | object, // объект автоматически сериализуется в JSON с Content-Type: application/json
      timeoutMs?: number      // по умолчанию 15000 (диапазон 500..60000 мс)
    }
    ```
  - **Важно:** НЕ держит блокировку Jint во время ожидания сети! На HTTP-кодах `4xx`/`5xx` **НЕ выбрасывает исключение**, а корректно возвращает `{ ok: false, status: 404, body: "..." }`. Исключение (reject Promise / передача `{ ok: false, status: 0, body: "", error }` в `callback`) происходит только при сетевом сбое, таймауте, отмене или отсутствии права `network`.
- **Скачивание файлов через `ResilientDownloadService`**:  
  `api.http.download(url, destPath, callback?)` -> `Promise<string>` *(возвращает полный путь `destPath`)*
  - Требует право `"network"` **и** право на путь `destPath` (`dataDir()` без прав, папка сборки — `"fs.instances"`, иной путь — `"fs.full"`). Защищённые пути заблокированы.
  - Опциональный `callback(fullPath, errorMessage)` при успехе получает `(fullPath)`, при ошибке — `(null, errorMessage)` и Promise отклоняется (`reject`).
- **Legacy-синхронные методы** *(оставлены для обратной совместимости; бросают ошибку при статусе >= 400)*:
  - `api.http.get(url)` -> `string`
  - `api.http.postJson(url, bodyObjOrString)` -> `string`

### 3.8. `api.minecraft` *(требует `network`)*
- `api.minecraft.pingServer(host, port?, timeoutMs?, callback?)` -> `Promise<PingResult>`
  - Все следующие вызовы полностью поддерживаются:
    - `pingServer("mc.hypixel.net").then(...)` (`port = 25565`, `timeoutMs = 4000`)
    - `pingServer("host", 25565, (res) => ...)`
    - `pingServer("host", 25565, 3000, (res) => ...)`
    - `pingServer("host", (res) => ...)`
  - Объект результата `PingResult` (как в `.then(res => ...)`, так и в `callback(res)` — при ошибке не бросает необработанный reject при сетевом сбое, а всегда передаёт структурированный объект с `online: false`):
    ```ts
    {
      success: boolean,
      online: boolean,       // алиас success
      motd: string,
      version: string,
      onlinePlayers: number,
      maxPlayers: number,
      max: number,           // алиас maxPlayers
      latencyMs: number,
      error: string          // пустая строка при успехе; текст ошибки при сбое
    }
    ```

### 3.9. `api.fs` — файловая система
Внутри `api.fs.dataDir()` все вызовы работают без повышенных прав. Для путей сборок требуется `"fs.instances"`, для остальных путей — `"fs.full"`.
- `api.fs.dataDir()` -> `string`
- `api.fs.join(...parts)` -> `string` (безопасная склейка пути ОС через `Path.Combine`)
- `api.fs.exists(path)` -> `boolean`
- `api.fs.dirExists(path)` -> `boolean`
- `api.fs.readText(path)` -> `string` (UTF-8)
- `api.fs.writeText(path, content)` -> `void` (создаёт родительские каталоги)
- `api.fs.createDir(path)` -> `void`
- `api.fs.listDir(path)` -> `string[]` (массив полных путей файлов и подпапок в указанной директории)
- `api.fs.copyDir(sourceDir, targetDir, overwrite = true)` -> `void`
- `api.fs.zipDir(sourceDir, zipFilePath)` -> `void`
- `api.fs.deleteFile(path)` -> `void`
- `api.fs.deleteDir(path, recursive = true)` -> `void`
- `api.fs.move(sourcePath, destPath, overwrite = true)` -> `void` (перемещает или переименовывает файл или папку. Для папки запрещено указывать её родителя или потомка как назначение. При замене существующую папку сначала перемещают в резервную; если перенос не удался, её восстанавливают. Перенос папок между томами не гарантируется)
- `api.fs.unzip(zipPath, destDir, overwrite = true)` -> `void` (использует `ZipHelper.SafeExtractZip` с защитой от Zip-Slip)

### 3.10. `api.timers`
- `api.timers.setTimeout(fn, ms)` -> `timerId: number` (минимум `50` мс)
- `api.timers.setInterval(fn, ms)` -> `timerId: number` (минимум `500` мс)
- `api.timers.clearTimeout(timerId)` -> `void`
- `api.timers.clearInterval(timerId)` -> `void`

### 3.11. `api.log`
- `api.log.info(message)`, `api.log.warn(message)`, `api.log.error(message)` — записываются в общий `LauncherLog` с тегом `[Plugin:<id>]`.

### 3.12. События и хуки (`api.on*`, алиасы `api.events.*` и `api.hooks.*`)
Поддерживаются оба стиля: `api.onGameExited(...)`, `api.events.onGameExited(...)`, `api.hooks.onGameExited(...)`.

| Хук | Сигнатура колбэка и детали |
|---|---|
| `onBeforeGameLaunch(cb)` | `cb(ctx)` выполняется последовательно перед запуском. Если обработчик возвращает Promise, лаунчер ждёт его выполнения до 5 секунд, не удерживая блокировку JS. Изменения после `await` применяются до следующего обработчика; при отказе или таймауте ошибка регистрируется, изменения этого обработчика не применяются. Отмена запуска прерывает ожидание. Возвращайте Promise, а не запускайте работу без ожидания. Поля `ctx`: <br>- `ctx.instance` (`InstanceObject`) <br>- `ctx.extraJvmArgs` (`string[]`) и `ctx.addJvmArg(arg)` <br>- `ctx.envVars` (`{ [key]: string }`) и `ctx.setEnv(key, value)` <br>- `ctx.gameArgs` (`string[]`) и `ctx.addGameArg(arg)` <br>- `ctx.cancel` (`boolean`), `ctx.cancelReason` (`string`) — установите `ctx.cancel = true; ctx.cancelReason = "...";`, чтобы отменить запуск. |
| `onGameLaunched(cb)` | `cb(instance)` — `instance.launchSessionId` уникален для процесса. |
| `onGameExited(cb)` | `cb(instance, exitCode, details)` <br>Объект `details`: <br>- `details.userStopped` — остановка кнопкой лаунчера <br>- `details.tailLogs`: `string[]` — до **120 последних строк** текущего процесса (для старых источников — из лога профиля); `details.launchSessionId` совпадает с идентификатором запуска <br>- `details.crashReportPath`: `string \| null` — полный путь к свежему файлу в `<instance.path>\crash-reports\`, появившемуся после старта сессии (включая отчёты `crash-*-fml.txt`, при которых экран ошибки загрузчика закрыли с кодом `0`) <br>- `details.latestLogPath`: `string \| null` — путь к `<instance.path>\logs\latest.log`, если файл существует (`api.fs.readText` открывает файлы с `FileShare.ReadWrite \| FileShare.Delete` для чтения логов на лету) <br>- `details.jvmErrorLogPath`: `string \| null` — путь к свежему `hs_err_pid*.log` в `<instance.path>` текущей сессии. |
| `onLogReceived(cb)` | `cb(line)` — строка лога, прежний контракт. |
| `onGameLog(cb)` | `cb({launchSessionId, instanceId, timestamp, stream, message})`. `timestamp` — ISO 8601 UTC; `stream` — `stdout`, `stderr` или `launcher`. Для сообщений лаунчера и старых источников идентификаторы пусты. Не приписывайте их последнему профилю. |
| `onInstanceCreated(cb)` | `cb(instance)` |
| `onInstanceDeleted(cb)` | `cb(instanceId)` |
| `onInstanceSelected(cb)` | `cb(instance \| null)` |
| `onThemeChanged(cb)` | `cb(accentHex)` |
| `onLanguageChanged(cb)` | `cb(languageCode)` (например `"ru"`, `"en"`) |
| `onSettingChanged(cb)` | `cb(key, value)` — вызывается при изменении настройки пользователем или из `api.config.set`. |
| `onSettingButton(key, cb)` | `cb()` — вызывается при нажатии кнопки настройки типа `"button"` с данным `key`. |

Оба лог-хука вызываются в фоне, между событиями старта и выхода для соответствующего процесса. Очередь общая: при переполнении (2048 строк) отбрасывается самая старая ожидающая строка, но не события старта и выхода. Файловый лог ведётся отдельно. Для .NET переопределяйте `OnGameLog(PluginLogEntry)`; реализация по умолчанию вызывает `OnLogReceived(entry.Message)`.

### 3.13. UI-слоты (`api.ui` и `api.registerProfileAction`)
Все слоты поддерживают удаление и динамическое обновление через возвращаемый `handle`:
```ts
const handle = api.ui.addHomeWidget({ ... });
handle.update(newBlocksArray);
handle.setTitle("Новый заголовок");
handle.remove();
// Или через ui:
api.ui.removeSlot(slotId);
```

1. **Пункт контекстного меню сборки**:
   - `api.registerProfileAction({ id?, title, run: (instance) => void })` (также `api.ui.addProfileMenuItem(...)`, допустимы алиасы `handler`/`onClick` и форма `(title, fn)`).
2. **Страница в левом сайдбаре**:
   - `api.ui.addSidebarPage({ id, title, icon?, iconSvg?, order?, blocks?, render?: (handle) => Block[] })` -> `handle`
   - `icon` / `iconSvg`: SVG Path data (`"M12 2L..."`, необязательно).
3. **Виджет на главной странице (`Home`)**:
   - `api.ui.addHomeWidget({ id, title, placement?: "top" | "bottom", order?, blocks?, render?: (handle) => Block[] })` -> `handle` (`placement` по умолчанию `"top"`, `order` по умолчанию `100`).
4. **Вкладка внутри страницы инстанса**:
   - `api.ui.addInstanceTab({ id, title, icon?, iconSvg?, order?, blocks?, render?: (instance, ctx) => Block[] })` -> `slotId: string`
   - Примечание: `render` вызывается при открытии вкладки инстанса; вторым аргументом передаётся `ctx` (`{ id, instance, update(blocks), remove() }`).
5. **Кнопка действия на панели инстанса**:
   - `api.ui.addInstanceAction({ id, title, placement?: "overview" | "mods" | "modsToolbar", order?, isVisible?: (instance) => boolean, run: (instance) => void })` -> `slotId: string`
   - `placement`: `"overview"` (по умолчанию) или `"mods"` / `"modsToolbar"`.
6. **Диалоги, тосты, буфер обмена**:
   - `api.ui.showToast(message, tone?)` или `api.ui.showToast({ message, tone? })` (`tone`: `"success"` | `"error"` | `"warning"` — галочка `✓`, красный крестик `×` или треугольник `!`)
   - `api.ui.showDialog(title, message)`
   - `api.ui.copyText(text)` (алиас `copyToClipboard`)
7. **Центрированные интерактивные модальные окна v2 (`api.ui.showModal`)**:
   - Открывает центрированную карточку в `PluginModalsControl` поверх интерфейса (с поддержкой FIFO-очереди, `Interface Animations`, скролла контента, `Esc` и клика по фону):
   ```ts
   const modal = api.ui.showModal({
     title: "Анализ конфликта",        // если title и subtitle пустые (""), текстовая шапка автоматически скрывается
     subtitle: "Необязательный подзаголовок",
     width: 560,               // 320..960, по умолчанию 540
     maxHeight: 640,           // 260..860, по умолчанию 640
     fixedHeight: false,       // true = фиксирует высоту под окно и отключает общий внешний скролл
     disableOuterScroll: false,// true = авто-высота по контенту до maxHeight без внешнего скролла (удобно с `fill` + `"scroll"`)
     showCloseButton: true,    // крестик в шапке
     closeOnBackdrop: true,
     closeOnEscape: true,
     blocks: [ ... ],          // массив декларативных UI-блоков (см. 3.14)
     actions: [
       {
         id: "fix",
         text: "Исправить",
         style: "primary",     // "sub" | "primary" | "danger"
         align: "right",       // "left" | "right"
         disabled: false,
         closesModal: false,   // false = не закрывать после клика (для шага/прогресса)
         onClick: async (handle) => {
           handle.update({ blocks: [ /* обновлённый прогресс */ ] });
           // при возврате Promise кнопка автоматически блокируется на время выполнения
         }
       },
       { id: "close", text: "Закрыть", style: "sub", closesModal: true }
     ],
     onClose: (result) => { /* необязательный коллбэк */ }
   });

   // Возвращает JsModalHandle:
   modal.update([ ...newBlocks ]); // или modal.update({ title?, subtitle?, width?, maxHeight?, canClose?, blocks?, actions? })
   modal.close("custom-id", { fixed: true });
   const res = await modal.result;
   // res = { actionId: string | null, closedBy: "action" | "closeButton" | "backdrop" | "escape" | "pluginCall" | "pluginUnloaded" | "cancelled", cancelled: boolean, payload: any }
   ```
   - При выключении плагина активное/очередное окно автоматически закрывается и отсоединяется, а Promise в уже выгруженном JS не продолжает выполнение на закрытом движке.

### 3.14. Схема декларативных UI-блоков (для JS-плагинов)
Любой блок — JS-объект с полем `type`. Рендерер (`PluginDeclarativeBlockRenderers` + `PluginDeclarativeReconciler`) применяет токены `{DynamicResource ...}` и **обновляет контролы на месте (in-place)** при `handle.update(...)`, сохраняя сам экземпляр `ProgressBar`, скролл, а также фокус и позицию курсора активного `input` (по `id` или позиции).

| `type` | Поддерживаемые свойства |
|---|---|
| `"heading"` | `text: string`, `subtitle?: string` (или `description`) |
| `"text"` | `text: string`, `muted?: boolean` |
| `"badge"` | `text: string`, `tone?: "neutral" \| "accent" \| "info"` (другие тона мягко нормализуются в нейтральную палитру темы без жёлтых/красных плашек) |
| `"callout"` | `tone?: "neutral" \| "accent" \| "info"`, `title?: string`, `text?: string` (рендерится на базе `SurfaceBrush`/`PanelBrush`/`BorderDarkBrush`/`AccentBrush`) |
| `"code"` | `title?: string`, `text: string`, `minHeight?: number`, `maxHeight?: number` (по умолчанию `260`, прокручиваемый моноширинный `SelectableTextBlock`), `compact?: boolean`, `consoleStyle?: boolean` (подсветка `ERROR`/`WARN` в стиле консоли лаунчера), `actionText?: string`, `onClick?: () => void` (кнопка действия в правом верхнем углу) |
| `"kv"` | `title?: string`, `borderless?: boolean` (без карточки и рамки), `entries: [{ key: string, value: string, tone?: "neutral" \| "accent" \| "info" }]`, `compact?: boolean` |
| `"divider"` | визуальный разделитель `1px` (`BorderSoftBrush`) |
| `"card"` | `title?: string`, `subtitle?: string`, `compact?: boolean`, `children: Block[]` |
| `"row"` | `spacing?: number` (по умолчанию `8`), `wrap?: boolean` (по умолчанию `true`), `justify?: "start" \| "between"` (при `wrap: false`), `children: Block[]` |
| `"columns"` | `columnWidths?: string` (например `"1.35*,0.95*"`, по умолчанию `"*,*"`), `spacing?: number` (по умолчанию `12`), `fill?: boolean` (занимает оставшуюся высоту корневого контейнера), `children: Block[]` |
| `"stack"` | `spacing?: number`, `compact?: boolean`, `children: Block[]` |
| `"scroll"` | `spacing?: number`, `compact?: boolean`, `maxHeight?: number`, `children: Block[]` (независимая область вертикальной прокрутки) |
| `"list"` | `compact?: boolean`, `items: [{ title: string, subtitle?: string, rightText?: string, actionText?: string, actionStyle?: "sub" \| "primary" \| "danger", onClick?: () => void, onActionClick?: () => void }]` |
| `"input"` | `id?: string`, `label?: string`, `value?: string` (или `text`), `placeholder?: string`, `disabled?: boolean`, `onChange?: (text: string) => void` |
| `"toggle"` | `label: string`, `subtitle?: string` (или `description`), `value?: boolean`, `disabled?: boolean`, `onChange?: (checked: boolean) => void` |
| `"select"` | `label?: string`, `options: string[]`, `value?: string` (или `text`), `compact?: boolean`, `disabled?: boolean`, `onChange?: (selected: string) => void` |
| `"button"` | `text: string`, `style?: "sub" \| "primary" \| "danger"`, `compact?: boolean`, `disabled?: boolean`, `onClick?: () => void` |
| `"progress"` | `label?: string`, `value: number`, `max?: number` (по умолчанию `100`), `indeterminate?: boolean` (при `false` отображает проценты с `+tnum`) |

### 3.15. Переопределение темы (`api.theme`)
Позволяет читать и временно переопределять кисти палитры (`ImmutableSolidColorBrush` с поддержкой `{DynamicResource}`). При смене темы пользователем через `ZenithTheme.Apply` переопределения плагина сохраняются поверх обновлённой базы хоста, а при выключении плагина или `resetAll()` гарантированно откатываются в исходную палитру.

```ts
api.theme.getAccent();                 // -> "#10B981"
api.theme.getPalette();                // -> { AccentBrush: "#10B981", BgBrush: "#111216", ... }
api.theme.getBrush("AccentBrush");     // -> string | null
api.theme.setBrush("AccentBrush", "#E11D48"); // -> boolean
api.theme.setBrushes({ AccentBrush: "#E11D48", BgBrush: "#141418" });
api.theme.resetBrush("BgBrush");
api.theme.resetAll();
```

#### Реактивные правила v3

```js
const rule = api.ui.patch({screen:'Settings', name:'MyPanel', appendText:'Заметка', addClass:'notes'});
const style = api.theme.style({screen:'Settings', type:'TextBlock', class:'caption', foreground:'AccentBrush'});
rule.remove(); // досрочное снятие, в том числе с уже созданных узлов
```

Оба метода возвращают `{remove()}`. В `register` и последующих вызовах доступно до 64 активных правил суммарно. `screen` — необязательное имя `LauncherScreenId` из §4.2 без учёта регистра. Требуется точное `name` или `type` из `Button`, `TextBlock`, `Border`, `Panel`, `StackPanel`, `Grid`, `ListBoxItem`, `TextBox`. `type` включает наследников. Фильтры `name`, `type`, `class` объединяются по И. Строки и необязательный `id` до 80 символов.

Действия — `addClass` (латиница, цифры, `-`, `_`), `foreground` для текста и шаблонных контролов, `background` также для панелей и рамок. Укажите ключ кисти темы из §4.3. Ресурс остаётся динамическим. Только `api.ui.patch` также принимает `appendText` до 512 символов для именованной панели вне `ItemsHost`. Контейнер модалки подтверждения доверия (`PluginTrustModalRoot`) исключён из визуальных патчей, а плагинные переопределения кистей временно приостанавливаются на время её показа. Правила передаются по значению, не получают CLR-объекты и не исполняют JS при прокрутке. Снятие правила или выгрузка убирает слой. `theme.resetAll()` сбрасывает кисти, для стилей используйте `remove()`.

### 3.16. Каталог модов и безопасная замена (`api.catalog`)
- `api.catalog.identifyMod(filePath)` *(требует `network` и `fs.instances`)* -> `Promise<IdentifyResult>`: определяет проект по SHA-512 / SHA-1 через batch API Modrinth с fallback на локальный `ContentInstalledRegistry` и поиск по `modId`/имени файла. Принимаются только `.jar`/`.jar.disabled` внутри `dataDir()` или директорий сборок.
- `api.catalog.identifyMods(filePaths: string[])` *(требует `network` и `fs.instances`)* -> `Promise<{ [filePath]: IdentifyResult }>`.
- `api.catalog.findCompatibleVersion(request)` *(требует `network`; для `requesterFilePath` также требуется `fs.instances` и путь `.jar`/`.jar.disabled` внутри `dataDir()`/инстанса)* -> `Promise<CatalogVersionInfo | null>`: принимает `{ projectId?, modId?, query?, source?: "auto" | "modrinth" | "curseforge", gameVersion?, loader?, fileNameHint?, requesterFilePath?, versionRange? }` и подбирает совместимую версию мода (граф зависимостей запрашивающего `.jar` -> прямой slug Modrinth -> нормализованный мультипоиск Modrinth -> ранжированный CurseForge).
- `api.catalog.installMod(request, onProgress?)` *(требует `network` и `fs.instances`)* -> `Promise<{ success, instanceId, installedFileName, installedPath, backupFilePath, error }>`:
  - Для `.js`-плагинов требует обязательный валидный `expectedSha512` или `expectedSha1`, имя файла `.jar` (без reserved-имён Windows и ADS) и незапущенный профиль.
  - Скачивает файл во временный `.part`, проверяет `expectedSha512` / `expectedSha1`.
  - При `replaceFileName` перемещает старый `.jar` строго **вне** `mods/` в `<instance.path>\.zenith_backups\mods\<timestamp>_<fileName>` (чтобы не вызывать ложные конфликты дубликатов).
  - Обновляет `ContentInstalledRegistry` и мгновенно синхронизирует открытый `EditInstanceView`.

### 3.17. Инвентарь Java и Adoptium (`api.java`)
- `api.java.getRecommendedMajor(gameVersion)` *(без повышенных прав)* -> `number` (`8`, `17`, `21`, `25`).
- `api.java.listInstalled()` *(без повышенных прав)* -> `Promise<Array<{ path, majorVersion, versionText, architecture, source, isValid, isVulnerable }>>`. Сканирует кэш `%AppData%\.zenith\runtime\`, настроенные слоты, `JAVA_HOME`, `PATH`, каталоги вендоров и реестр Windows.
- `api.java.download(majorVersion, onProgress?)` *(требует `network`)* -> `Promise<{ success, majorVersion, javaPath, error }>`. Скачивает/устанавливает сборку Adoptium в `%AppData%\.zenith\runtime\` без неявного изменения выбранной пользователем Java у профилей.

---

### 3.18. Шина, команды и операции v3

```js
export function register(api) {
  const sub = api.bus.subscribe('notes.saved', (data, sender, topic) => api.log.info(sender));
  api.bus.export('notes.read', async data => api.config.get(data.key, ''));
  api.commands.register('notes.show', async data => {
    const text = await api.bus.request('notes.read', {key:'title'});
    api.ui.showToast(text);
    await api.bus.publish('notes.saved', {text});
    return text;
  }, 'Ctrl+Shift+N');
  api.hooks.before('ProfileCreate', c => {
    if (c.value === 'reserved') { c.cancel = true; c.cancelReason = 'Имя занято'; }
  }, 10);
  api.hooks.after('ProfileCreate', c => api.log.info(c.instanceId));
  // sub.remove() снимает только эту подписку
}
```

`api.bus.subscribe(topic, fn)`, `api.bus.export(topic, fn)`, `api.commands.register(id, fn, hotkey?)`, `api.hooks.before(kind, fn, order=100)` и `api.hooks.after(kind, fn, order=100)` возвращают `{remove()}`. `api.events` и `api.hooks` указывают на один объект. `api.bus.publish(topic, data?)` возвращает Promise завершения рассылки. `api.bus.request(topic, data?)` и `api.commands.execute(id, data?)` возвращают Promise результата или отклоняются при ошибке либо отсутствии обработчика. `api.commands.list()` возвращает массив `{id,owner,hotkey}`. Аргументы сообщений и команд — `(data, sender, topic)`. Допустимы синхронный ответ и Promise. Подробности общих лимитов и порядка в §4.8.

Хуки операций синхронны. Поля контекста `kind`, `instanceId`, `subject`, `value` — строки. В `before` редактируйте `value` либо задайте `cancel=true` и необязательный `cancelReason`. В `after` передаётся копия. Для `AccountSwitch` требуется `accounts.manage` даже для чтения. Для изменения `value` или отмены (`cancel=true`) в `.js`-плагинах требуется соответствующее право: `fs.instances` для профилей/модов/модпаков, `jvm.advanced` для Java, `accounts.manage` для аккаунтов; изменение `ConfigSave` доступно только `FullTrust`-плагинам. Цепочка `before`-хуков ограничена общим бюджетом 2 с, рассылка `publish` — 10 с. Для `.js`-плагинов действуют лимит 16 хоткеев на плагин и запрет системных/редакторских сочетаний (`Alt+F4`, `Alt+Tab`, `Ctrl+Alt+Delete`, `Win+*`, `Ctrl+C/V/X/A/Z/S`). Передавайте через шину только данные, предназначенные для других плагинов. Экспортируемые обработчики работают с правами своего владельца.

### 3.19. Встроенный AI-прокси диагностики (`api.ai`, только для встроенного `crash-doctor`)
Для сторонних `.js`-плагинов свойство `api.ai` равно `undefined`. Объект `api.ai` (сервис `AiCrashDoctorService` / `JsAiCrashApi`) предоставляется **только** управляемым `FullTrust`-плагинам и оригинальному встроенному `crash-doctor.js`, чей `id` и SHA-256 совпадают с эталонной копией в дистрибутиве:
- `api.ai.getConsent()` -> `{ asked: boolean, enabled: boolean }` — возвращает текущее состояние пользовательского согласия на отправку очищенных логов в AI-диагностику.
- `api.ai.setConsent(enabled)` -> `void` — сохраняет решение пользователя (включает или отключает облачный AI-анализ) и сбрасывает кэш `/ai/status`.
- `api.ai.getCachedAvailable()` -> `boolean | null` — мгновенное чтение 5-минутного кэша `/ai/status`.
- `api.ai.checkStatus(forceRefresh?)` -> `Promise<boolean>` — запрос `GET /ai/status` с кэшем на 5 минут.
- `api.ai.diagnose({ locale, minecraftVersion, loader, loaderVersion, javaMajor, ramMb, exitCode, signalName, crashSummary, logTail, mods })` -> `Promise<{ available, success, error?, diagnosis: { summary, confidence, actions } | null }>` — перед отправкой на клиенте удаляются PII-пути, токены, JWT, email, IPv4 и брендинг лаунчера (`AiCrashDoctorService.SanitizeLogText`), хвост лога ограничивается `<= 8 КБ` UTF-8, список модов `<= 400`, а возвращённые AI действия проходят строгий белый список (`install_mod`, `update_mod`, `disable_mod`, `update_loader`, `change_java`, `change_ram`). При `available: false` или `503` UI плагина тихо откатывается на офлайн-анализ.

## 4. Управляемые .NET-плагины (`.dll`, Full Trust)

### 4.1. Общие правила и сборка вне репозитория лаунчера
`.NET`-плагин — стандартная библиотека классов `net10.0`, ссылающаяся на **`ZenithLauncher.PluginApi.dll`** (поставляется рядом с лаунчером в папке установки `%LocalAppData%\Zenith Launcher\ZenithLauncher.PluginApi.dll`).

Пример `.csproj` для сборки полностью за пределами репозитория лаунчера:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <Reference Include="$(LocalAppData)\Zenith Launcher\ZenithLauncher.PluginApi.dll">
      <Private>false</Private>
      <ExcludeAssets>runtime</ExcludeAssets>
    </Reference>
  </ItemGroup>

  <!-- Добавляйте Avalonia (версия должна совпадать с хостом: 12.1.1) ТОЛЬКО если создаёте кастомный Avalonia UI -->
  <ItemGroup>
    <PackageReference Include="Avalonia" Version="12.1.1" ExcludeAssets="runtime" />
  </ItemGroup>
</Project>
```

**Важно про деплой и внешние зависимости**:
- Если плагин не использует сторонние NuGet-пакеты (кроме API хоста и Avalonia), достаточно положить один `MyPlugin.dll` в `%AppData%\.zenith\plugins\`.
- Если плагин использует собственные библиотеки, разместите их в **подпапке** `%AppData%\.zenith\plugins\my-plugin\`:
  ```text
  plugins/my-plugin/
    MyPlugin.dll
    MyPlugin.plugin.json   (опциональный sidecar-манифест)
    SomeDependency.dll     (будет проигнорирован сканером плагинов, но загружен ALC при необходимости)
  ```
- Формат необязательного **`<AssemblyName>.plugin.json`**:
  ```json
  {
    "id": "my-dotnet-plugin",
    "name": "My .NET Plugin",
    "version": "1.0.0",
    "author": "AuthorName",
    "description": "Описание для отображения до подтверждения доверия."
  }
  ```
- Атрибут точки входа `[ZenithPlugin]` (извлекается пассивно до подтверждения доверия, перекрывает sidecar JSON при загрузке):
  ```csharp
  [ZenithPlugin("my-dotnet-plugin", "My .NET Plugin", "1.0.0", Author = "AuthorName", Description = "...")]
  public sealed class MyPlugin : IZenithPlugin
  ```
- Настройка `ExcludeAssets="runtime"` (и `<Private>false</Private>`) гарантирует, что в папку плагина не попадут дубликаты `ZenithLauncher.PluginApi.dll` и `Avalonia.*.dll` — плагин обязан использовать сборки из хоста через общий `AssemblyLoadContext`.

### 4.2. Полные C#-контракты (`ZenithLauncher.PluginApi`)

```csharp
namespace ZenithLauncher.PluginApi;

[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class ZenithPluginAttribute : Attribute
{
    public ZenithPluginAttribute(string id, string name, string version = "1.0.0");
    public ZenithPluginAttribute(string id, string name, string version, string author, string description);
    public string Id { get; }
    public string Name { get; }
    public string Version { get; }
    public string Author { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public enum PluginSettingKind { Bool, String, Number, Select, Button }

public sealed class PluginSettingSchema
{
    public string Key { get; init; } = string.Empty;
    public PluginSettingKind Kind { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public object? DefaultValue { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();
    public string? ButtonText { get; init; }
}

public sealed class PluginProfileActionDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
}

public sealed class PluginInstanceInfo
{
    public string LaunchSessionId { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string LoaderType { get; init; } = "Vanilla";
    public string LoaderVersion { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string Group { get; init; } = string.Empty;
    public bool IsRunning { get; init; }
}

public sealed class PluginAccountInfo
{
    public string Username { get; init; } = string.Empty;
    public string AccountType { get; init; } = string.Empty;
}

public sealed class PluginAccountListEntry
{
    public string Id { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public string AccountType { get; init; } = string.Empty;
    public bool IsActive { get; init; }
}

public sealed class BeforeLaunchContext
{
    public required PluginInstanceInfo Instance { get; init; }
    public List<string> ExtraJvmArgs { get; } = new();
    public Dictionary<string, string> EnvVars { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> GameArgs { get; } = new();
    public bool Cancel { get; set; }
    public string? CancelReason { get; set; }
}

public sealed class PluginLaunchOptions
{
    public string? QuickPlayServer { get; init; }
    public IReadOnlyList<string> ExtraGameArgs { get; init; } = Array.Empty<string>();
}

public sealed class PluginModInfo
{
    public string FileName { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public bool IsEnabled { get; init; } = true;
}

public sealed class PluginHttpRequestOptions
{
    public string Url { get; init; } = string.Empty;
    public string Method { get; init; } = "GET";
    public Dictionary<string, string>? Headers { get; init; }
    public string? Body { get; init; }
    public int TimeoutMs { get; init; } = 15000;
}

public sealed class PluginHttpResponse
{
    public bool Ok { get; init; }
    public int Status { get; init; }
    public string Body { get; init; } = string.Empty;
    public string? Error { get; init; }
}

public sealed record PluginLogEntry(string LaunchSessionId, string InstanceId, DateTimeOffset Timestamp, string Stream, string Message);

public sealed class PluginGameExitInfo
{
    public bool UserStopped { get; init; }
    public required PluginInstanceInfo Instance { get; init; }
    public int ExitCode { get; init; }
    public IReadOnlyList<string> TailLogs { get; init; } = Array.Empty<string>();
    public string? CrashReportPath { get; init; }
    public string? LatestLogPath { get; init; }
    public string? JvmErrorLogPath { get; init; }
}

public sealed class PluginInstanceSettingsInfo
{
    public string InstanceId { get; init; } = string.Empty;
    public string GameVersion { get; init; } = string.Empty;
    public string LoaderType { get; init; } = "Vanilla";
    public string LoaderVersion { get; init; } = string.Empty;
    public int EffectiveRamMb { get; init; } = 4096;
    public int? InstanceRamMb { get; init; }
    public int GlobalRamMb { get; init; } = 4096;
    public int MinRamMb { get; init; } = 512;
    public string JavaMode { get; init; } = "Recommended";
    public string CustomJavaPath { get; init; } = string.Empty;
    public string EffectiveJvmArgs { get; init; } = string.Empty;
    public string? InstanceJvmArgs { get; init; }
    public int SystemMemoryMb { get; init; } = 8192;
}

public sealed class PluginInstanceSettingsUpdate
{
    public string? GameVersion { get; init; }
    public string? LoaderType { get; init; }
    public string? LoaderVersion { get; init; }
    public string? JavaMode { get; init; }
    public string? CustomJavaPath { get; init; }
    public int? MinRamMb { get; init; }
    public int? RamMb { get; init; }
    public string? JvmArgs { get; init; }
    public bool ResetJavaToRecommended { get; init; }
    public bool ClearInstanceJvmArgs { get; init; }
    public IReadOnlyList<string>? RemoveJvmArgTokens { get; init; }
}

public enum HomeWidgetPlacement { Top, Bottom }
public enum InstanceActionPlacement { OverviewToolbar, ModsToolbar }

public sealed class PluginSidebarPageDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? IconSvgData { get; init; }
    public int Order { get; init; } = 100;
    public Func<Control?> Factory { get; init; } = static () => null;
}

public sealed class PluginHomeWidgetDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public HomeWidgetPlacement Placement { get; init; } = HomeWidgetPlacement.Top;
    public int Order { get; init; } = 100;
    public Func<Control?> Factory { get; init; } = static () => null;
}

public sealed class PluginInstanceTabDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? IconSvgData { get; init; }
    public int Order { get; init; } = 100;
    public Func<PluginInstanceInfo, Control?> Factory { get; init; } = static _ => null;
}

public sealed class PluginInstanceActionDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public InstanceActionPlacement Placement { get; init; } = InstanceActionPlacement.OverviewToolbar;
    public int Order { get; init; } = 100;
    public Func<PluginInstanceInfo, bool>? IsVisible { get; init; }
    public Func<PluginInstanceInfo, Task> ExecuteAsync { get; init; } = static _ => Task.CompletedTask;
}

public sealed class PluginOverlayDescriptor
{
    public string Id { get; init; } = string.Empty;
    public int ZIndex { get; init; } = 0;
    public bool IsHitTestVisible { get; init; } = false;
    /// <summary>When true, mounts strictly inside the Row 1 workspace layer below the top header, console drawer, and modals.</summary>
    public bool WorkspaceOnly { get; init; }
    public Func<Control?> Factory { get; init; } = static () => null;
}

public struct PluginColliderSnapshot
{
    public int RuntimeId;
    public string PageKey;
    public string SurfaceId;
    public float Left;
    public float Top;
    public float Right;
    public float Bottom;
    public float ClipLeft;
    public float ClipTop;
    public float ClipRight;
    public float ClipBottom;
    public float CornerRadiusLeft;
    public float CornerRadiusRight;
    public float ScrollOffsetX;
    public float ScrollOffsetY;
    public bool IsVisible;
    public bool IsScopeActive;
    public bool HasClipRect;
}

/// <summary>Exposes host-annotated layout collider snapshots and workspace lifecycle cues for overlay plugins.</summary>
public interface ISnowColliderService
{
    string AppDataDir { get; }
    bool IsCollectionActive { get; set; }
    string ActivePageKey { get; }
    bool IsModalOccluded { get; }
    event Action? LayoutDirty;
    event Action<string>? ActivePageChanged;
    event Action? FlushRequested;
    void CollectSnapshots(Avalonia.Visual overlayRoot, List<PluginColliderSnapshot> output);
}

public sealed class PluginServerPingResult
{
    public bool Success { get; init; }
    public string Motd { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public int OnlinePlayers { get; init; }
    public int MaxPlayers { get; init; }
    public long LatencyMs { get; init; }
    public string? Error { get; init; }
}

public interface IPluginHost
{
    string LauncherVersion { get; }
    string PluginsDirectory { get; }
    string CurrentLanguage { get; }

    IReadOnlyList<PluginInstanceInfo> GetInstances();
    PluginInstanceInfo? GetSelectedInstance();
    PluginInstanceInfo? GetInstanceById(string instanceId);

    PluginAccountInfo? GetActiveAccount();
    IReadOnlyList<PluginAccountListEntry> ListAccounts();
    PluginAccountListEntry AddOfflineAccount(string username);
    bool SetActiveAccount(string idOrUsername);
    bool RemoveOfflineAccount(string idOrUsername);

    void ShowToast(string message);
    void ShowToast(string message, string? tone);
    void ShowDialog(string title, string message);
    void CopyTextToClipboard(string text);

    void LogInfo(string pluginId, string message);
    void LogWarn(string pluginId, string message);
    void LogError(string pluginId, string message);

    string HttpGetText(string url);
    string HttpPostJson(string url, string jsonBody);
    Task<PluginHttpResponse> SendHttpAsync(PluginHttpRequestOptions options, CancellationToken ct = default);
    Task DownloadFileAsync(string url, string destPath, CancellationToken ct = default);

    string GetPluginDataDir(string pluginId);
    bool FileExists(string path);
    bool DirectoryExists(string path);
    string ReadFileText(string path);
    void WriteFileText(string path, string content);
    void CreateDirectory(string path);
    void CopyDirectory(string sourceDir, string targetDir, bool overwrite = true);
    void ZipDirectory(string sourceDir, string zipFilePath);
    void DeleteFile(string path);
    void DeleteDirectory(string path, bool recursive = true);
    void MovePath(string sourcePath, string destPath, bool overwrite = true);
    void UnzipArchive(string zipPath, string destDir, bool overwrite = true);
    IReadOnlyList<string> ListDirectory(string path);

    Dictionary<string, JsonElement> LoadPluginConfig(string pluginId);
    void SavePluginConfig(string pluginId, Dictionary<string, JsonElement> values);
    void NotifyConfigUpdated(string pluginId, string key, JsonElement value);

    Window? GetMainWindow();
    void OpenInstanceFolder(string instanceId, string? subfolder = null);
    bool OpenInstanceFile(string instanceId, string relativePath) => false;
    IReadOnlyList<PluginModInfo> GetInstanceMods(string instanceId);
    PluginInstanceSettingsInfo? GetInstanceSettings(string instanceId);
    Task<bool> UpdateInstanceSettingsAsync(string instanceId, PluginInstanceSettingsUpdate update);
    Task<bool> SetModEnabledAsync(string instanceId, string modFileName, bool enabled);
    void OpenInstanceSettings(string instanceId, string? tab = null);
    Task<bool> LaunchInstanceAsync(string instanceId, PluginLaunchOptions? options = null);
    bool KillInstance(string instanceId);
    Task<PluginServerPingResult> PingMinecraftServerAsync(string host, int port = 25565, int timeoutMs = 4000);
    void SetDiscordOverride(string? details, string? state);
    void ClearDiscordOverride();

    void RegisterSidebarPage(PluginSidebarPageDescriptor descriptor);
    void RegisterHomeWidget(PluginHomeWidgetDescriptor descriptor);
    void RegisterInstanceTab(PluginInstanceTabDescriptor descriptor);
    void RegisterInstanceAction(PluginInstanceActionDescriptor descriptor);
    void RegisterOverlayControl(PluginOverlayDescriptor descriptor);
    void UpdateSlotTitle(string slotId, string title);
    void UnregisterUiSlot(string slotId);

    // v2 SDK свойства
    IServiceProvider Services { get; }
    CancellationToken LifetimeToken { get; }
}

// v2 контракты (ZenithLauncher.PluginApi / PluginContractsV2.cs):
public static class PluginHostExtensions
{
    public static T? GetService<T>(this IPluginHost host) where T : class;
    public static T GetRequiredService<T>(this IPluginHost host) where T : class;
}

public enum PluginModalClosedBy { Action, CloseButton, Backdrop, Escape, PluginCall, PluginUnloaded, Cancelled }

public sealed class PluginModalActionDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string Style { get; init; } = "sub";
    public bool IsEnabled { get; init; } = true;
    public bool ClosesModal { get; init; } = true;
    public Func<IPluginModalHandle, Task>? OnClick { get; init; }
}

public sealed class PluginNativeModalRequest
{
    public string Title { get; init; } = string.Empty;
    public string? Subtitle { get; init; }
    public double Width { get; init; } = 540;
    public double MaxHeight { get; init; } = 640;
    public bool ShowCloseButton { get; init; } = true;
    public bool CloseOnBackdrop { get; init; } = true;
    public bool CloseOnEscape { get; init; } = true;
    public Func<IPluginModalHandle, Control?> ContentFactory { get; init; } = static _ => null;
    public IReadOnlyList<PluginModalActionDescriptor> Actions { get; init; } = Array.Empty<PluginModalActionDescriptor>();
}

public sealed class PluginModalResult
{
    public string? ActionId { get; init; }
    public PluginModalClosedBy ClosedBy { get; init; }
    public object? Payload { get; init; }
    public bool IsCancelled { get; }
}

public interface IPluginModalHandle
{
    string ModalId { get; }
    CancellationToken CancellationToken { get; }
    void UpdateHeader(string? title, string? subtitle = null);
    void SetCanClose(bool canClose);
    void UpdateActions(IReadOnlyList<PluginModalActionDescriptor> actions);
    void Close(string? actionId = null, object? payload = null);
}

public interface IPluginModalService
{
    Task<PluginModalResult> ShowModalControlAsync(PluginNativeModalRequest request, CancellationToken ct = default);
    void CloseAllForPlugin();
}

public interface IPluginThemeService
{
    string CurrentAccentHex { get; }
    IReadOnlyDictionary<string, string> GetPaletteHexMap();
    string? GetBrushHex(string resourceKey);
    bool SetBrush(string resourceKey, string hexColor);
    void SetBrushes(IReadOnlyDictionary<string, string> overrides);
    void ResetBrush(string resourceKey);
    void ResetAllBrushes();
    IDisposable InjectStyle(IStyle style);
    IDisposable InjectResourceDictionary(IResourceProvider dictionary);
}

public enum LauncherScreenId
{
    MainWindow, Sidebar, BottomLaunchBar, Profiles, Modpacks,
    EditInstance,
    [Obsolete("Unified into LauncherScreenId.Modpacks")]
    ContentBrowser, // Routed to ModpacksPane (LauncherScreenId.Modpacks) for backwards compatibility
    Settings, ServerManager, Accounts,
    CreateProfile, PluginPage = 12
}

public sealed class ScreenPatchContext
{
    public LauncherScreenId ScreenId { get; }
    public Control OriginalControl { get; }
    public Control CurrentControl { get; }
    public object? DataContext { get; }
    public void ReplaceContent(Control replacement);
    public void WrapContent(Func<Control, Control> wrapperFactory);
}

public interface IScreenInterceptor
{
    LauncherScreenId TargetScreen { get; }
    int Order => 100;
    void Intercept(ScreenPatchContext context);
}

public sealed class VisualPatchContext
{
    public LauncherScreenId ScreenId { get; }
    public Control Target { get; }
    public void SetProperty<T>(AvaloniaProperty<T> property, T value);
    public void InsertChild(Panel panel, int index, Control child);
    public void AddChild(Panel panel, Control child);
    public void AddClass(Control control, string className);
    public void OnRevert(Action revertAction);
}

public sealed class VisualPatchDescriptor
{
    public string Id { get; init; } = string.Empty;
    public LauncherScreenId? TargetScreen { get; init; }
    public string? ElementName { get; init; }
    public Type? TargetType { get; init; }
    public Func<Control, bool>? Predicate { get; init; }
    public Action<VisualPatchContext> Apply { get; init; } = static _ => { };
}

public interface IPluginUiPatchService
{
    IDisposable RegisterScreenInterceptor(IScreenInterceptor interceptor);
    IDisposable RegisterScreenInterceptor(LauncherScreenId screenId, Action<ScreenPatchContext> intercept, int order = 100);
    IDisposable RegisterVisualPatch(VisualPatchDescriptor descriptor);
}

// v2 Catalog, Java & Mod Audit сервисы (ZenithLauncher.PluginApi / PluginContractsV2.CatalogAndJava.cs):
public interface IPluginCatalogService
{
    Task<PluginCatalogIdentifyResult> IdentifyModAsync(string filePath, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, PluginCatalogIdentifyResult>> IdentifyModsAsync(IReadOnlyList<string> filePaths, CancellationToken ct = default);
    Task<PluginCatalogVersionInfo?> FindCompatibleVersionAsync(PluginCatalogFindRequest request, CancellationToken ct = default);
    Task<PluginCatalogInstallResult> InstallModAsync(PluginCatalogInstallRequest request, IProgress<double>? progress = null, CancellationToken ct = default);
}

public interface IPluginJavaService
{
    int GetRecommendedMajor(string? gameVersion);
    Task<IReadOnlyList<PluginJavaInstallation>> ListInstalledAsync(CancellationToken ct = default);
    Task<PluginJavaDownloadResult> DownloadAdoptiumAsync(int majorVersion, IProgress<double>? progress = null, CancellationToken ct = default);
}

public interface IPluginModAuditService
{
    PluginModCompatibilityReport? AnalyzeInstance(string instanceId);
}
// Каждая запись PluginModCompatibilityReport.Issues (PluginModCompatibilityIssue) содержит:
// FileName, ConflictingFileName (имя .jar целевого конфликтующего мода при IncompatibleModConflict), ModId, ModName,
// InstalledVersion, Kind, Reason, DetectedLoaders, ExpectedMinecraftRanges, RequiredModId, RequiredVersionRange.

public interface ICustomSettingsViewPlugin
{
    Control? CreateSettingsView();
}

public interface IZenithPlugin : IDisposable
{
    IReadOnlyList<PluginSettingSchema> SettingsSchema => Array.Empty<PluginSettingSchema>();
    IReadOnlyList<PluginProfileActionDescriptor> ProfileActions => Array.Empty<PluginProfileActionDescriptor>();

    void Initialize(IPluginHost host);

    Task OnBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default) => Task.CompletedTask;
    Task OnGameLaunchedAsync(PluginInstanceInfo instance) => Task.CompletedTask;
    Task OnGameExitedAsync(PluginInstanceInfo instance, int exitCode) => Task.CompletedTask;
    Task OnGameExitedAsync(PluginGameExitInfo exitInfo) => OnGameExitedAsync(exitInfo.Instance, exitInfo.ExitCode);
    void OnLogReceived(string line) { }
    void OnGameLog(PluginLogEntry entry) => OnLogReceived(entry.Message);
    Task OnInstanceCreatedAsync(PluginInstanceInfo instance) => Task.CompletedTask;
    Task OnInstanceDeletedAsync(string instanceId) => Task.CompletedTask;
    Task OnInstanceSelectedAsync(PluginInstanceInfo? instance) => Task.CompletedTask;
    Task OnThemeChangedAsync(string accentHex) => Task.CompletedTask;
    Task OnLanguageChangedAsync(string languageCode) => Task.CompletedTask;
    void OnSettingChanged(string key, object? value) { }
    Task OnSettingButtonAsync(string key) => Task.CompletedTask;
    Task OnProfileActionAsync(string actionId, PluginInstanceInfo instance) => Task.CompletedTask;
}
```

### 4.3. Правила Avalonia UI для `.NET`-плагинов (темизация без хардкода)
При создании собственных Avalonia-контролов (`CreateSettingsView()`, `Factory` в `SidebarPage`, `HomeWidget`, `InstanceTab`, `Overlay`):
- **Никаких захардкоженных цветов (`#1E1E22`, `Brushes.White`, `Color.Parse(...)`)** в стилях, кроме динамических ресурсов темы! Используйте `{DynamicResource ...}` (или `[!BackgroundProperty] = control.GetResourceObservable("CardBrush").ToBinding()` / `new DynamicResourceExtension("CardBrush")` в C#).
- Проверенные ключи ресурсов `ZenithTheme`:
  - **Поверхности**: `BgBrush`, `SidebarBgBrush`, `SurfaceBrush`, `ContentSurfaceBrush`, `CardBrush`, `CardAltBrush`, `PanelBrush`, `FieldBrush`, `InputFocusBrush`, `ChipBrush`, `IconChipBrush`, `LogSidebarBrush`, `OverlayBrush`
  - **Акценты**: `AccentBrush`, `OnAccentBrush`, `AccentSoftBrush`, `AccentDimBrush`, `AccentBorderBrush`, `AccentTranslucentBrush`
  - **Границы**: `BorderDarkBrush`, `BorderStrongBrush`, `BorderCardSoftBrush`, `BorderInputBrush`, `BorderHoverBrush`, `BorderEditorBrush`, `BorderIconBrush`, `BorderSoftBrush`
  - **Текст**: `TextPrimaryBrush`, `TextSecondaryBrush`, `TextSoftBrush`, `TextLabelBrush`, `TextMutedBrush`, `TextSubtleBrush`, `TextFaintBrush`, `TextPlaceholderBrush`, `TextCaptionBrush`, `TextDisabledBrush`
  - **Шрифт**: `AppFontFamily`
  - **Классы кнопок**: `"primaryBtn"`, `"subBtn"`, `"dangerBtn"`
- **UI-поток**: любые обращения к Avalonia UI из фоновых задач (`Task.Run`, таймеры, события игры) выполняйте через `Dispatcher.UIThread.Post(...)`.
- **Доступ к сервисам хоста (`IServiceProvider`)**: Full-Trust `.dll`-плагины могут запрашивать через `host.GetService<T>()` как v2-сервисы (`IPluginModalService`, `IPluginThemeService`, `IPluginUiPatchService`, `IPluginCatalogService`, `IPluginJavaService`, `IPluginModAuditService`), так и сервисы ядра лаунчера (`IInstanceService`, `ILaunchService`, `IAccountService`, `ModLoaderService`, `CatalogModResolverService`, `JavaInventoryService`, `MainWindow`). Для обратной совместимости с хостом сборка `Zenith Launcher` подгружается из `Default` ALC.
- **Корректная выгрузка collectible `AssemblyLoadContext`**: создавайте UI-деревья через композицию стандартных контролов Avalonia (`new StackPanel`, `new Grid`, `new Border`, `new Button`), **не наследуйтесь от `Control`/`StackPanel`/`UserControl`** внутри сборки плагина — статические реестры `AvaloniaPropertyRegistry` / `Type` удерживают подклассы `Control` в памяти и блокируют выгрузку ALC.
- **Чистка ресурсов**: в `Dispose()` обязательно вызывайте `_host.UnregisterUiSlot(...)` и отменяйте подписки на события; `IDisposable`-хендлы `InjectStyle`, `InjectResourceDictionary`, `RegisterScreenInterceptor` и `RegisterVisualPatch` также автоматически откатываются через `PluginLifecycleScope`.

---

#### Реактивный `IPluginUiPatchService` v3

`RegisterVisualPatch(VisualPatchDescriptor)` из §4.2 действует на уже смонтированные и вновь загруженные узлы, включая шаблоны, вкладки, flyout по владельцу и дочерние окна. Пустой `TargetScreen` подходит всем экранам. При смене `DataContext` строка проверяется заново. `Predicate` должен быть быстрым. `Apply` выполняется в потоке UI, снятие идёт в обратном порядке при освобождении узла, регистрации или плагина. `SetProperty` для `StyledProperty` временно перекрывает привязку. Для сторонних подписок всегда вызывайте `OnRevert`. Вставки через `InsertChild` и `AddChild` исключены из повторного патчинга.

```csharp
host.GetRequiredService<IPluginUiPatchService>().RegisterVisualPatch(new() {
    TargetScreen = LauncherScreenId.EditInstance, TargetType = typeof(ListBoxItem),
    Apply = p => p.AddClass(p.Target, "notesRow")
});
```

### 4.5. Навигация и вложенные экраны v3 (.NET Full Trust)

Регистрации привязаны к `host.LifetimeToken`. Каждый метод регистрации возвращает `IDisposable` для досрочного удаления. При отключении и при ошибке `Initialize` хост снимает их автоматически. Вызывайте навигацию и меняйте UI в потоке Avalonia.

```csharp
var nav = host.GetRequiredService<IPluginNavigationService>();
nav.RegisterRoute("notes/show", "Заметки", route =>
    new TextBlock { Text = route.Parameters.TryGetValue("text", out var text) ? text : "" });
nav.OnBeforeNavigate(ctx => {
    if (ctx.To.Path == "notes/show" && !ctx.To.Parameters.ContainsKey("text")) ctx.Cancel = true;
    if (ctx.To.Path == "settings" && ctx.To.Parameters.ContainsKey("addons"))
        ctx.RedirectTo = "settings?tab=Plugins";
}, order: 20);
nav.OnAfterNavigate(ctx => host.LogInfo("notes", $"{ctx.From.Path} -> {ctx.To.Path}"));
bool opened = nav.Navigate("zenith://notes/show?text=Hello%20world");
```

`IPluginNavigationService.Current`, `BeforeNavigateContext.From/To` и `PluginNavigation.From/To` возвращают `PluginRoute` с `string Path` и `IReadOnlyDictionary<string,string> Parameters`. `Navigate(string link)` принимает внутреннюю ссылку с необязательным `zenith://`. Путь регистронезависимый, сегменты из латиницы, цифр, `-_.`. Повторная регистрация запрещена. `RegisterRoute(string path, string title, Func<PluginRoute,Control> factory)` создаёт новый свободный контрол при каждом входе, включая возврат по истории. `OnBeforeNavigate(Action<BeforeNavigateContext>, int order=100)` и `OnAfterNavigate(Action<PluginNavigation>, int order=100)` синхронны, идут по возрастанию `order`, затем в порядке регистрации. Перенаправление повторяет проверку, максимум 10 проходов. Вложенный вызов, отмена, неизвестный адрес или ошибка фабрики дают `false` без записи в историю. При удалении активного маршрута хост открывает профили без хуков.

Встроены `profiles`, `accounts`, `createprofile`, `settings?tab=Game|Java|General|Appearance|Plugins`, `editinstance?id=…&tab=Logs`, `servermanager?id=…`, `modpacks` или `modpacks?id=…&type=mod&world=…` для профиля, `pluginpage?id=…` для полного ID боковой страницы. Вкладки редактора используют имена `Overview`, `Logs`, `Mods`, `Resource Packs`, `Shader Packs`, `Data Packs`, `Worlds`, `Servers`, `Screenshots`, `Settings`.

```csharp
var surfaces = host.GetRequiredService<IPluginSurfaceService>();
surfaces.RegisterInterceptor("settings/java", ctx =>
    ctx.WrapContent(child => new Border { Child = child }), order: 10);
```

`RegisterInterceptor(string target, Action<SurfacePatchContext> intercept, int order=100)` применяет слои по возрастанию порядка. Контекст содержит `Target`, `OriginalControl`, `CurrentControl`, `DataContext`. Используйте `WrapContent(Func<Control,Control>)` с переданным контейнером, `AddOverlay(Control)` или `ReplaceContent(Control)`. Для своих подписок добавьте `OnRevert(Action)` при каждом применении. При изменении слоёв, скрытии или демонтаже хост выполняет очистку в обратном порядке. Доступные цели перечислены ниже.

- `catalog/project` для `ProjectDetailsView`.
- `settings/` с `game`, `java`, `general`, `appearance`, `plugins`.
- `editor/` с `overview`, `logs`, `mods`, `resourcepacks`, `shaders`, `datapacks`, `worlds`, `servers`, `screenshots`, `settings`.
- `modal/` с `info`, `update`, `plugin` (включая v2), `plugin-details`, `import`, `group`, `add-to-instance`, `java`, `create`, `delete-account`, `delete-profile`, `delete-pack`, `hardware`, `discard-theme`, `ely-error`. При замене карточки сохраняйте возможность закрытия через команды её модели.

### 4.6. Перехват сервисов v3 (.NET Full Trust)

У старого `host.GetRequiredService<PluginServiceRegistry>()` регистрации `Register` и `RegisterFactory` действуют до выгрузки владельца. При совпадении типов видна последняя активная регистрация. `Unregister<T>` и `Clear` снимают только записи вызывающего плагина. Чтобы перехватить вызовы уже созданных моделей, используйте `IPluginServiceMiddleware`.

`host.GetRequiredService<IPluginServiceMiddleware>().Intercept<T>(PluginServiceInterceptor interceptor, int priority = 0)` возвращает `IDisposable`. Сначала вызывается слой с большим `priority`, при равенстве — зарегистрированный раньше. Каждый вызов читает актуальную цепочку, даже через ссылку на сервис, полученную до загрузки плагина. После `Dispose()` или отката уже снятые слои пропускаются. Внутренние транзакции профилей и подписки на события идут напрямую в исходный сервис.

`PluginServiceInterceptor` принимает `PluginServiceCall call` и `Func<object?> next`, возвращает `object?`. `call.ServiceType` — `Type` интерфейса, `call.Method` — `MethodInfo`, `call.Arguments` — изменяемый массив `object?[]`. Вызовите `next()` один раз для продолжения или верните своё значение того же типа. Для `void` верните `null`, для `Task<T>` верните задачу того же типа. Исключение передаётся вызывающему коду без повторного выполнения операции. Не вызывайте из перехватчика тот же метод через `host.GetService`.

Доступны `IPluginThemeService` и `IPluginCatalogService` из SDK. Для интерфейсов ядра добавьте ссылку на `Zenith Launcher.dll` с `<Private>false</Private>` и используйте `net10.0-windows`. В `ZenithLauncher.Services` доступны `ILaunchService`, `IInstanceService`, `IAccountService`, `IUpdateService`, `ILauncherThemeService.Apply(LauncherConfigData)`. В `ZenithLauncher.Services.Catalog` доступны `ICatalogSearchService.SearchAsync(CatalogQuery,int offset,int limit,CancellationToken)` и `ICatalogDownloadService.DownloadAsync(IReadOnlyList<string> urls,string destination,string fileName,string? sha256,Action<string> status,CancellationToken,int maxRounds=2)`.

```csharp
var services = host.GetRequiredService<IPluginServiceMiddleware>();
services.Intercept<IPluginCatalogService>((call, next) => {
    if (call.Method.Name == nameof(IPluginCatalogService.FindCompatibleVersionAsync))
        host.LogInfo("my-plugin", "Поиск версии");
    return next();
}, priority: 10);
```

### 4.7. Собственные источники модов и модпаков v3 (.NET Full Trust)

В `Initialize` вызовите `host.GetRequiredService<IPluginContentRegistry>().RegisterProvider(provider)`. Контракты ниже входят в `ZenithLauncher.PluginApi`. Регистрация возвращает `IDisposable`, плагин также может реализовать интерфейс сам и передать `this`.

```csharp
public interface IPluginContentProvider
{
    string Id { get; }
    string DisplayName { get; }
    Task<PluginContentPage> SearchAsync(PluginContentQuery query, CancellationToken ct);
    Task<IReadOnlyList<PluginContentVersion>> GetVersionsAsync(string projectId, CancellationToken ct);
}
public sealed record PluginContentQuery(string Text, string ProjectType, string Sort, string GameVersion,
    IReadOnlyList<string> Versions, IReadOnlyList<string> Loaders, string Category, int Offset, int Limit);
public sealed record PluginContentPage(IReadOnlyList<PluginContentProject> Projects, int Total);
public sealed record PluginContentProject(string Id, string Title, string Author, string Description,
    IReadOnlyList<string> GameVersions, IReadOnlyList<string> Loaders, long Downloads = 0,
    DateTime Updated = default, string IconUrl = "", string ProjectUrl = "");
public sealed record PluginContentVersion(string Id, string Version, string FileName, string DownloadUrl,
    IReadOnlyList<string> GameVersions, IReadOnlyList<string> Loaders, string? Sha256 = null,
    DateTime Published = default, string Changelog = "");
```

`Id` источника — стабильное уникальное имя из 1–64 латинских букв, цифр, `-_.`, без учёта регистра. Зарезервированы `modrinth`, `curseforge`, `all`, `both`, `auto`. Источник доступен отдельно в фильтре и в общей выдаче для `mod` и `modpack`. Возвращайте стабильный ID проекта внутри источника и `Total` до разбиения на страницы. `Offset` увеличивается на число возвращённых проектов. Пустая страница завершает выдачу. Учитывайте фильтры и отмену `ct` при поиске и чтении версий.

`GetVersionsAsync` вызывается для карточки, диалога выбора профиля и перед установкой. Указывайте совместимые версии игры и загрузчики. Хост выбирает закреплённый ID или последнюю совместимую версию по `Published`. Передавайте HTTP(S) URL и простое имя файла `.jar`, `.mrpack` либо `.zip` с поддерживаемым манифестом Modrinth или CurseForge. Необязательный `Sha256` содержит 64 шестнадцатеричных символа. Лаунчер загружает файл, проверяет хеш при наличии и устанавливает его штатным способом. Отключение источника отменяет запросы и убирает его из фильтра. Установленные файлы остаются у пользователя.

### 4.8. Обмен, команды и pre/post-хуки v3 для .NET и JS

Все три сервиса получаются через `host.GetRequiredService<T>()`. Каждая регистрация возвращает `IDisposable` и снимается автоматически при откате, включая ошибку `Initialize`. `JsonElement` — из `System.Text.Json`.

```csharp
var bus = host.GetRequiredService<IPluginEventBus>();
bus.Subscribe("notes.saved", (m, ct) => { host.LogInfo("notes", m.Sender); return Task.CompletedTask; });
bus.Export("notes.echo", (m, ct) => Task.FromResult(m.Data));
var commands = host.GetRequiredService<IPluginCommandRegistry>();
commands.Register("notes.send", (m, ct) => bus.RequestAsync("notes.echo", m.Data, ct), "Ctrl+Shift+N");
var hooks = host.GetRequiredService<IPluginOperationHooks>();
hooks.Before(PluginOperationKind.ProfileCreate, c => c.Value = c.Value.Trim(), order: 20);
hooks.After(PluginOperationKind.ProfileCreate, op => host.LogInfo("notes", op.InstanceId));
```

- `PluginMessage(string Sender, string Topic, JsonElement Data)` содержит ID отправителя от хоста, тему или ID команды и копию JSON (по умолчанию `null`). У хоткея отправитель пустой. `PluginRequestHandler(PluginMessage message, CancellationToken ct)` возвращает `Task<JsonElement>`.
- `IPluginEventBus.Subscribe(string topic, Func<PluginMessage,CancellationToken,Task> handler)` и `Export(string topic, PluginRequestHandler handler)`. `PublishAsync(string topic, JsonElement data=default, CancellationToken ct=default)` возвращает `Task`, вызывает подписчиков по очереди, изолирует ошибки. `RequestAsync` с теми же параметрами возвращает `Task<JsonElement>` единственного экспорта.
- `IPluginCommandRegistry.Register(string id, PluginRequestHandler handler, string? hotkey=null)`, `List()` возвращает `IReadOnlyList<PluginCommand>` с `Id`, `Owner`, `Hotkey`. `ExecuteAsync(string id, JsonElement data=default, CancellationToken ct=default)` возвращает `Task<JsonElement>`. Горячие клавиши глобальны в активном главном окне, обрабатываются после дочерних контролов, пропускают ввод текста и подтверждение доверия. Синтаксис Avalonia `KeyGesture`, обязателен Ctrl, Alt или Meta, Alt+F4 зарезервирован. Совпадение сочетания, ID команды или имени экспорта вызывает исключение до изменения реестра.
- Идентификаторы без учёта регистра, от 1 до 128 латинских букв, цифр и `-_. /:` без пробелов. На владельца до 256 регистраций шины и команд и до 128 хуков. На сообщение и результат по 64 КиБ UTF-8, до 16 вложенных вызовов. Хост отменяет ожидание через 5 секунд и при выгрузке любой стороны. Учитывайте токен в коде обработчика. Вызовы идут в потоке инициатора или продолжения, переходите в UI через диспетчер.
- `IPluginOperationHooks.Before(PluginOperationKind kind, Action<BeforeOperationContext> handler, int order=100)` и `After(PluginOperationKind kind, Action<PluginOperation> handler, int order=100)`. Сначала меньший порядок, затем более ранняя регистрация. `BeforeOperationContext.Operation` — неизменяемый `PluginOperation(PluginOperationKind Kind, string InstanceId, string Subject, string Value)`. Меняйте строку `context.Value`, для отмены установите `Cancel` и при желании `CancelReason`. Изменения видны следующему обработчику. Недопустимые значения и исключения обработчика пропускаются. Отмена прерывает цепочку, ядро возвращает признак отказа либо `OperationCanceledException`. Post приходит только после успешной операции. Вложенный вызов того же вида из синхронного обработчика запрещён.

| `PluginOperationKind` / имя в JS | `Subject` | Изменяемое `Value` |
|---|---|---|
| `ProfileCreate`, `ProfileClone` | версия игры или ID исходного профиля | имя нового профиля. При обычном создании `InstanceId` присваивается к post |
| `ProfileEdit` | `name` при переименовании папки, `group` при сохранении метаданных | имя либо группа соответственно |
| `ProfileDelete`, `ModpackDelete` | имя профиля или ID пакета | `delete` или `backup` для сохранения отдельной папки в `.zenith_backups/profiles`. Общие каталоги сохраняются |
| `ModInstall`, `ModUpdate` | ID проекта, при ручном импорте пусто | простое имя `.jar`, до 200 символов. Нельзя перенаправить запись на существующий файл. Для графа зависимостей post следует за общей записью реестра |
| `ModDelete` | ID проекта или имя файла | `delete` или `backup` для копирования в `.zenith_backups/mods` профиля |
| `ModpackInstall`, `ModpackUpdate` | ID проекта | имя профиля. Установка ещё одной версии из того же источника считается обновлением в отдельном профиле. За pre пакета следует `ProfileCreate`, при удалении — `ProfileDelete` |
| `AccountSwitch` | предыдущий ID | целевой ID аккаунта, без токенов. Учитывается автоматический выбор при добавлении и удалении |
| `ConfigSave` | `language` | язык сохраняемого снимка (`Auto`, `English`, `Українська`, `Русский`, `Türkçe`, `Deutsch`, `Français`). Повтор дисковой записи использует тот же снимок |
| `JavaSelect` | версия игры | номер слота `8`, `11`, `16`, `17`, `21`, `25` строкой при запуске. Явный путь пользователя имеет приоритет |

### 4.9. Композиция экранов, панелей и шаблонов v3 (.NET Full Trust)

Получите `IPluginUiBuilderService` через `host.GetRequiredService<IPluginUiBuilderService>()`. Вызов `Create(Action<PluginUiBuilder> build)` возвращает `IPluginUiView` с `Control Root`, `void Update(Action<PluginUiBuilder> build)` и `Dispose()`. Создание и обновление выполняются в UI-потоке. Возвращайте `Root` из фабрик маршрутов, диалогов, вкладок, виджетов, настроек и панелей. Каждому родителю нужен отдельный экземпляр. При снятии временного слоя вызовите `ctx.OnRevert(view.Dispose)`. При выгрузке хост автоматически освобождает оставшиеся представления и шаблоны.

```csharp
var ui = host.GetRequiredService<IPluginUiBuilderService>();
host.GetRequiredService<IPluginNavigationService>().RegisterRoute("notes/edit", "Заметки", _ => {
    var name = "";
    var notes = new List<string>();
    IPluginUiView? view = null;
    void Render(PluginUiBuilder b) => b.Heading("Заметки").Card("Новая запись", card => card
        .Input("note", "Текст", name, text => name = text)
        .Button("Добавить", () => { notes.Add(name); name = ""; view!.Update(Render); }, "primary"))
        .Each(notes, (row, text) => row.Text(text));
    view = ui.Create(Render);
    return view.Root;
});
```

Для полной замены экрана вызовите `ctx.ReplaceContent(view.Root)` в обработчике `RegisterScreenInterceptor`. Пока экран открыт, хост хранит исходный контрол и возвращает его при снятии замены или выгрузке плагина, даже если за это время прошла сборка мусора.

Методы `PluginUiBuilder` возвращают тот же builder для цепочек. `Update` заново описывает содержимое. Хост переиспользует совместимые контролы, поддерживает фокус и каретку `Input` с постоянным `id` и заменяет обработчики. Для действий используйте синхронные делегаты, для фоновой работы учитывайте `host.LifetimeToken` и возвращайтесь в UI через диспетчер. Цвета, стили кнопок и тона совпадают с §3.14.

```csharp
Heading(string text, string subtitle = "")
Text(string text, bool muted = false)
Badge(string text, string tone = "neutral")
Callout(string title, string text, string tone = "neutral")
Code(string text, string title = "")
Divider()
Card(string title, Action<PluginUiBuilder> build)
Row(Action<PluginUiBuilder> build, bool wrap = true, double spacing = 8)
Each<T>(IEnumerable<T> items, Action<PluginUiBuilder,T> template)
Button(string text, Action click, string style = "sub", bool enabled = true)
Input(string id, string label, string value, Action<string> change, string placeholder = "", bool enabled = true)
Toggle(string label, bool value, Action<bool> change, string subtitle = "", bool enabled = true)
Select(string label, IEnumerable<string> options, string value, Action<string> change, bool enabled = true)
Progress(string label, double value, double maximum = 100, bool indeterminate = false)
```

`Each<T>` разворачивает коллекцию при построении. Для виртуализации больших списков `ui.Template(Action<PluginUiBuilder,string> build)` возвращает `Avalonia.Controls.Templates.IDataTemplate` для строковых элементов. Например, `new ListBox { ItemsSource = names.ToArray(), ItemTemplate = ui.Template((row, name) => row.Button(name, () => Open(name))) }`. `Open` реализует плагин. Передавайте строковые идентификаторы, храните свои модели в плагине. Типы контролов и шаблонов принадлежат хосту, типы плагина не нужно регистрировать в Avalonia. Снятие представления отключает его обработчики даже у сохранённых контролов. Сторонние подписки, собственные статические кэши и фоновые задачи по-прежнему требуют очистки в плагине.

## 5. Частые ошибки и подводные камни (проверяйте перед сдачей)

1. **Потеря фокуса в `input` при `handle.update()`**: при перерисовке формы с полем ввода всегда задавайте `id: "my-input"` на объекте `{ type: "input", id: "..." }` и не плодите вызовы `handle.update()` на каждый символ без надобности — лаунчер сохранит фокус и позицию каретки только по совпадающему `id` (или стабильной позиции).
2. **`api.http.request` вместо `api.http.get` и `fetch`**: `fetch` не существует. `api.http.get` блокирует Jint на время запроса и бросает исключение на статус 4xx/5xx. Используйте асинхронный `api.http.request({ url, ... }).then(res => ...)` — он не блокирует UI/плагин и корректно возвращает `{ ok, status, body }` даже на `404`/`429`.
3. **Устаревший вызов `pingServer` с 3/4 аргументами без проверки `res.online`**: `pingServer(host, port, timeoutMs, cb)` поддерживает и `Promise`, и 4-й аргумент `cb`, всегда возвращая объект `{ success, online, motd, version, onlinePlayers, maxPlayers, latencyMs, error }`. Проверяйте `res.online`.
4. **Недостающие `permissions` в `manifest`**: если плагин читает файлы сборок — нужна `"fs.instances"`; делает HTTP/ping — `"network"`; скачивает файл в папку сборки — сразу `["network", "fs.instances"]`; ставит `-javaagent:...` или `JAVA_TOOL_OPTIONS` — `"jvm.advanced"`.
5. **Оверрайд Discord или настройки не сбрасываются**: при выключении плагина лаунчер сам сбрасывает `discord.clearOverride()` и таймеры, но внутри логики (например, в `onGameExited`) вызывайте `api.discord.clearOverride()`, если статус привязан к событию.
6. **Хардкод путей вместо `api.fs.join(...)`**: используйте `api.fs.join(api.fs.dataDir(), "cache.json")` и `api.fs.join(inst.path, "mods")` вместо конкатенации строк через `\\` или `/`.

---

## 6. Три готовых эталонных шаблона

### Шаблон A (`.js`): Виджет «Избранные сервера» на Главной с пингом и запуском в 1 клик
Использует `api.ui.addHomeWidget`, `api.minecraft.pingServer`, `api.launch.start(..., { quickPlayServer })`, `api.timers.setInterval`, стабильный `id` для `input` и `api.config`.

```js
export const manifest = {
  id: "favorite-servers-widget",
  name: "Favorite Servers",
  version: "1.0.0",
  author: "Zenith Community",
  description: "Показывает онлайн избранного сервера на Главной и запускает выбранную сборку прямо на него.",
  permissions: ["network"]
};

export const settings = [
  {
    key: "autoPingSec",
    type: "number",
    title: "Интервал автопроверки (сек)",
    default: 60,
    min: 15,
    max: 600,
    step: 15
  }
];

export function register(api) {
  let widgetHandle = null;
  let intervalId = 0;
  let draftHost = String(api.config.get("savedHost", "mc.hypixel.net") || "mc.hypixel.net");
  let lastStatus = null;
  let isPinging = false;

  function renderBlocks() {
    const selected = api.instances.getSelected();
    const statusText = isPinging
      ? "Проверка сервера..."
      : !lastStatus
        ? "Нажмите «Пинг», чтобы узнать онлайн."
        : lastStatus.online
          ? `${lastStatus.onlinePlayers}/${lastStatus.maxPlayers} игроков • ${lastStatus.latencyMs} мс (${lastStatus.version || "Minecraft"})`
          : `Офлайн: ${lastStatus.error || "нет ответа"}`;

    return [
      {
        type: "card",
        title: "Быстрый вход на сервер",
        children: [
          {
            type: "input",
            id: "fav-server-host",
            label: "Адрес сервера",
            placeholder: "play.example.net:25565",
            value: draftHost,
            onChange: (val) => {
              draftHost = String(val || "").trim();
              api.config.set("savedHost", draftHost);
            }
          },
          { type: "text", text: statusText, muted: !lastStatus || !lastStatus.online },
          {
            type: "row",
            spacing: 8,
            children: [
              {
                type: "button",
                text: isPinging ? "Пинг..." : "Пинг",
                style: "sub",
                onClick: () => runPing()
              },
              {
                type: "button",
                text: selected ? `Играть (${selected.name})` : "Нет выбранного профиля",
                style: "primary",
                onClick: () => {
                  const inst = api.instances.getSelected();
                  if (!inst) {
                    api.ui.showToast("Сначала выберите профиль Minecraft.");
                    return;
                  }
                  if (!draftHost) {
                    api.ui.showToast("Введите адрес сервера.");
                    return;
                  }
                  api.launch.start(inst.id, { quickPlayServer: draftHost })
                    .then((started) => {
                      if (!started) api.ui.showToast("Запуск отменён или уже выполняется.");
                    })
                    .catch((err) => api.ui.showToast("Ошибка запуска: " + err));
                }
              }
            ]
          }
        ]
      }
    ];
  }

  function redraw() {
    if (widgetHandle) widgetHandle.update(renderBlocks());
  }

  function parseHostPort(raw) {
    const parts = String(raw || "").trim().split(":");
    const host = parts[0];
    const port = parts.length > 1 ? parseInt(parts[1], 10) : 25565;
    return { host, port: Number.isFinite(port) && port > 0 ? port : 25565 };
  }

  function runPing() {
    const target = parseHostPort(draftHost);
    if (!target.host || isPinging) return;

    isPinging = true;
    redraw();

    api.minecraft.pingServer(target.host, target.port, 4000, (res) => {
      isPinging = false;
      lastStatus = res;
      redraw();
    });
  }

  function resetInterval() {
    if (intervalId) api.timers.clearInterval(intervalId);
    const sec = Math.max(15, Number(api.config.get("autoPingSec", 60)) || 60);
    intervalId = api.timers.setInterval(() => runPing(), sec * 1000);
  }

  widgetHandle = api.ui.addHomeWidget({
    id: "favorite-server-widget",
    title: "Сервер дня",
    placement: "top",
    order: 50,
    render: () => renderBlocks()
  });

  api.onSettingChanged((key) => {
    if (key === "autoPingSec") resetInterval();
  });

  api.onInstanceSelected(() => redraw());

  resetInterval();
  runPing();
}
```

---

### Шаблон B (`.js`): Анализатор крашей по событию `onGameExited`
Использует `api.onGameExited(instance, exitCode, details)`, `api.instances.getMods`, `api.fs.readText`/`writeText` и страницу в сайдбаре.

```js
export const manifest = {
  id: "crash-analyzer",
  name: "Crash Analyzer",
  version: "1.0.0",
  author: "Zenith Community",
  description: "Автоматически разбирает краши Minecraft, находит причину и сохраняет отчёт со списком модов.",
  permissions: ["fs.instances"]
};

export const settings = [
  {
    key: "autoOpenDialog",
    type: "bool",
    title: "Показывать уведомление при краше",
    default: true
  }
];

export function register(api) {
  let lastReport = null;
  let pageHandle = null;

  function detectCause(textBlob) {
    const rules = [
      { re: /OutOfMemoryError|Java heap space/i, reason: "Нехватка памяти JVM (увеличьте -Xmx в настройках профиля)." },
      { re: /MixinApplyError|MixinTransformerError/i, reason: "Конфликт Mixin между модами или неверная версия загрузчика." },
      { re: /Missing or unsupported mandatory dependencies|ModResolutionException/i, reason: "Отсутствует обязательный зависимый мод (библиотека)." },
      { re: /EXCEPTION_ACCESS_VIOLATION|nvoglv64|atio6axx/i, reason: "Сбой графического драйвера или несовместимые шейдеры." }
    ];
    for (const r of rules) {
      if (r.re.test(textBlob)) return r.reason;
    }
    return "Точная сигнатура не распознана; проверьте последние строки лога ниже.";
  }

  function renderPage() {
    if (!lastReport) {
      return [
        { type: "heading", text: "Анализатор крашей", subtitle: "Ожидание завершения игры с кодом ошибки." },
        { type: "text", text: "Когда сборка завершится с кодом != 0, здесь появится диагностика.", muted: true }
      ];
    }

    return [
      { type: "heading", text: `Краш: ${lastReport.instanceName}`, subtitle: `Код выхода: ${lastReport.exitCode} • ${lastReport.timestamp}` },
      { type: "badge", text: lastReport.reason, tone: "danger" },
      {
        type: "row",
        spacing: 8,
        children: [
          {
            type: "button",
            text: "Открыть папку crash-reports",
            style: "sub",
            onClick: () => api.instances.openFolder(lastReport.instanceId, "crash-reports")
          },
          {
            type: "button",
            text: "Копировать сводку",
            style: "primary",
            onClick: () => {
              api.ui.copyText(lastReport.summary);
              api.ui.showToast("Сводка краша скопирована в буфер.");
            }
          }
        ]
      },
      {
        type: "card",
        title: `Активные моды (${lastReport.enabledModsCount})`,
        children: [
          { type: "text", text: lastReport.modsPreview || "Моды не найдены.", muted: true }
        ]
      },
      {
        type: "card",
        title: "Хвост лога",
        children: [
          { type: "text", text: lastReport.tailText || "Лог недоступен.", muted: true }
        ]
      }
    ];
  }

  pageHandle = api.ui.addSidebarPage({
    id: "crash-analyzer-page",
    title: "Краши",
    order: 250,
    render: () => renderPage()
  });

  api.onGameExited((instance, exitCode, details) => {
    if (exitCode === 0) return;

    const tailLines = (details && Array.isArray(details.tailLogs)) ? details.tailLogs : [];
    const crashPath = details ? details.crashReportPath : null;
    let crashText = "";

    if (crashPath && api.fs.exists(crashPath)) {
      try { crashText = api.fs.readText(crashPath); } catch (e) { api.log.warn("Read crash error: " + e); }
    }

    const combined = crashText + "\n" + tailLines.join("\n");
    const reason = detectCause(combined);
    const enabledMods = api.instances.getMods(instance.id).filter(m => m.isEnabled);
    const modsPreview = enabledMods.slice(0, 12).map(m => `${m.name} (${m.version || "?"})`).join(", ");
    const tailText = tailLines.slice(-15).join("\n");

    const summary = `[${instance.name}] Exit ${exitCode}\nПричина: ${reason}\nКраш-репорт: ${crashPath || "нет"}\nМодов: ${enabledMods.length}`;

    lastReport = {
      instanceId: instance.id,
      instanceName: instance.name,
      exitCode,
      timestamp: new Date().toLocaleTimeString(),
      reason,
      enabledModsCount: enabledMods.length,
      modsPreview,
      tailText,
      summary
    };

    const dumpFile = api.fs.join(api.fs.dataDir(), `last-crash-${instance.id}.txt`);
    api.fs.writeText(dumpFile, summary + "\n\n" + tailLines.join("\n"));

    if (pageHandle) pageHandle.update(renderPage());
    if (api.config.get("autoOpenDialog", true)) {
      api.ui.showToast(`Краш ${instance.name}: ${reason}`);
    }
  });
}
```

---

### Шаблон C (`.dll` / C#): Компактный плагин для сборки вне репозитория
Показывает атрибут `[ZenithPlugin]`, `IZenithPlugin`, `ICustomSettingsViewPlugin`, темизированный UI на `{DynamicResource ...}`, Discord RPC override и `BeforeLaunchContext` (`EnvVars` + `GameArgs`).

`MySamplePlugin.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="$(LocalAppData)\Zenith Launcher\ZenithLauncher.PluginApi.dll">
      <Private>false</Private>
      <ExcludeAssets>runtime</ExcludeAssets>
    </Reference>
    <PackageReference Include="Avalonia" Version="12.1.1" ExcludeAssets="runtime" />
  </ItemGroup>
</Project>
```

`MySamplePlugin.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using ZenithLauncher.PluginApi;

namespace MySamplePlugin;

[ZenithPlugin(
    "sample-dotnet-addon",
    "Sample .NET Addon",
    "1.0.0",
    Author = "YourName",
    Description = "Добавляет Discord-префикс, env-флаг запуска и панель действий профиля.")]
public sealed class SampleAddon : IZenithPlugin, ICustomSettingsViewPlugin
{
    private IPluginHost? _host;
    private string _customTag = "Modded Survival";

    public IReadOnlyList<PluginSettingSchema> SettingsSchema { get; } =
    [
        new PluginSettingSchema
        {
            Key = "tag",
            Kind = PluginSettingKind.String,
            Title = "Статус для Discord",
            DefaultValue = "Modded Survival"
        }
    ];

    public void Initialize(IPluginHost host)
    {
        _host = host;
        var cfg = host.LoadPluginConfig("sample-dotnet-addon");
        if (cfg.TryGetValue("tag", out var elem) && elem.ValueKind == System.Text.Json.JsonValueKind.String)
            _customTag = elem.GetString() ?? _customTag;

        host.RegisterInstanceAction(new PluginInstanceActionDescriptor
        {
            Id = "ping-mods-count",
            Title = "Моды профиля",
            Placement = InstanceActionPlacement.OverviewToolbar,
            Order = 120,
            ExecuteAsync = inst =>
            {
                var mods = host.GetInstanceMods(inst.Id);
                host.ShowToast($"{inst.Name}: установлено {mods.Count} мод(ов).");
                return Task.CompletedTask;
            }
        });
    }

    public Task OnBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default)
    {
        context.EnvVars["ZENITH_PROFILE_ID"] = context.Instance.Id;
        context.GameArgs.Add("--width");
        context.GameArgs.Add("1280");
        return Task.CompletedTask;
    }

    public Task OnGameLaunchedAsync(PluginInstanceInfo instance)
    {
        _host?.SetDiscordOverride($"Играет в {instance.Name}", _customTag);
        return Task.CompletedTask;
    }

    public Task OnGameExitedAsync(PluginGameExitInfo exitInfo)
    {
        _host?.ClearDiscordOverride();
        if (exitInfo.ExitCode != 0)
            _host?.LogWarn("sample-dotnet-addon", $"Game exited with {exitInfo.ExitCode}, crash={exitInfo.CrashReportPath ?? "none"}");
        return Task.CompletedTask;
    }

    public void OnSettingChanged(string key, object? value)
    {
        if (key == "tag" && value != null)
            _customTag = value.ToString() ?? _customTag;
    }

    public Control? CreateSettingsView()
    {
        var border = new Border
        {
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1)
        };
        border[!Border.BackgroundProperty] = new DynamicResourceExtension("CardBrush");
        border[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderCardSoftBrush");

        var title = new TextBlock { Text = "Внешний статус активен при запуске сборки." };
        title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");

        var btn = new Button { Content = "Проверить тост" };
        btn.Classes.Add("primaryBtn");
        btn.Click += (_, _) => _host?.ShowToast($"Тег: {_customTag}");

        border.Child = new StackPanel
        {
            Spacing = 8,
            Orientation = Orientation.Vertical,
            Children = { title, btn }
        };
        return border;
    }

    public void Dispose()
    {
        if (_host == null) return;
        _host.UnregisterUiSlot("ping-mods-count");
        _host.ClearDiscordOverride();
    }
}
```

### 4.4. Практический паттерн v2 для `.js`-плагина (реактивная модалка, аудит, каталог)
Ниже приведён рабочий шаблон по мотивам реактивного `crash-doctor.js` v2.2.0 (без фоновых вкладок сайдбара и без лишней текстовой шапки; детектирует ошибки и на лету по `onLogReceived`, и при выходе с кодом `0`/ненулевым; при нажатии на кнопку установки зависимости/мода блокируется только конкретная кнопка, а ошибки автофиксов выводятся прямо в карточке модалки + тостом `tone: "error"`):

```js
export const manifest = {
  id: "pack-assistant-v2",
  name: "Pack Assistant",
  version: "2.2.0",
  permissions: ["fs.instances", "network"]
};

export function register(api) {
  api.onGameExited((instance, exitCode, details) => {
    if (exitCode === 0 && !details.crashReportPath && !details.jvmErrorLogPath) return;

    const report = api.instances.auditMods(instance.id);
    if (!report || report.incompatibleModsCount === 0) return;

    api.ui.showModal({
      title: "Проверка совместимости — " + instance.name,
      subtitle: instance.version + " " + instance.loaderType,
      width: 660,
      blocks: [
        { type: "kv", entries: [{ key: "Доминантная цель", value: (report.dominantMinecraftVersion || "-") + " " + (report.dominantLoader || ""), tone: "accent" }] },
        {
          type: "card",
          title: report.isWholeModpackMismatch ? "Версия сборки не совпадает с профилем" : "Найдены несовместимые моды",
          children: [{ type: "text", text: "Не подходят: " + report.incompatibleModsCount + " из " + report.totalEnabledMods, muted: true }]
        }
      ],
      actions: [
        {
          id: "fix-first",
          text: "Переустановить первый несовместимый",
          style: "primary",
          closesModal: false,
          onClick: async (m) => {
            const first = report.issues[0];
            if (!first) return;
            m.update({ blocks: [{ type: "progress", label: "Поиск версии " + first.modName, value: 35, max: 100 }] });
            const ver = await api.catalog.findCompatibleVersion({ modId: first.modId, query: first.modName, gameVersion: instance.version, loader: instance.loaderType });
            if (!ver) return;
            await api.catalog.installMod({ instanceId: instance.id, version: ver, replaceFileName: first.fileName }, (p) => {
              m.update({ blocks: [{ type: "progress", label: "Установка " + ver.fileName, value: Math.round(p * 100), max: 100 }] });
            });
            m.update({ blocks: [{ type: "card", title: "Готово", children: [{ type: "text", text: "Установлен " + ver.fileName, muted: true }] }] });
          }
        },
        { id: "close", text: "Закрыть", style: "sub", closesModal: true }
      ]
    });
  });
}
```
