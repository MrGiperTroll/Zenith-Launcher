export const manifest = {
  id: "crash-doctor",
  name: "Crash Doctor",
  version: "2.7.1",
  author: "MrGiperTroll",
  description: "Diagnoses Minecraft launch and mod crashes in a guided modal with automatic dependency and version fixes.",
  permissions: ["fs.instances", "network", "jvm.advanced"]
};

export const settings = [
  {
    key: "autoModalOnCrash",
    type: "bool",
    title: "Show diagnostic window after crash",
    description: "Automatically open the centered Crash Doctor window when Minecraft closes with an error.",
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

const SYSTEM_IDS = {
  minecraft: 1, java: 1, forge: 1, neoforge: 1, neoforged: 1,
  fabric: 1, fabricloader: 1, "fabric-loader": 1,
  quilt_loader: 1, "quilt-loader": 1, fml: 1, lowcodefml: 1, mclanguage: 1
};

const FABRIC_API_MODRINTH_ID = "P7dR8mSH";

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
  "pt-BR": {
    nav_title: "Crash Doctor",
    tab_title: "Diagnóstico",
    heading_sub: "Análise das causas de falhas e recuperação guiada.",
    empty_title: "Nenhuma falha detectada até agora",
    empty_desc: "Quando um perfil é encerrado com erro, o Crash Doctor analisa aqui os relatórios de falhas, logs, Java e mods instalados.",
    btn_scan_selected: "Inspecionar perfil selecionado",
    btn_scan_this: "Verificar logs novamente",
    btn_open_modal: "Abrir janela de diagnóstico",
    btn_launch_again: "Reiniciar perfil",
    btn_copy_summary: "Copiar resumo",
    btn_open_crash_file: "Abrir relatório de falha",
    btn_open_crash: "Abrir pasta crash-reports",
    btn_open_mods: "Abrir mods",
    btn_open_settings: "Configurações do perfil",
    btn_open_logs: "Abrir logs",
    btn_open_config: "Abrir pasta config",
    btn_close: "Fechar",
    btn_cancel: "Cancelar",
    badge_exit: "Código de saída: {0}",
    status_mod_loading_open: "Erro ao carregar mods no jogo aberto",
    status_mod_loading_error: "Erro ao carregar mods",
    badge_no_errors: "Nenhum padrão fatal identificado",
    card_causes: "Causas detectadas e correções",
    card_applied: "Alterações realizadas",
    card_summary: "Resumo",
    card_evidence: "Problemas detectados",
    no_causes_desc: "Nenhum padrão de falha conhecido apareceu nos logs recentes. Confira os detalhes abaixo ou abra o relatório completo.",
    kv_profile: "Perfil",
    kv_version: "Versão",
    kv_mods: "Mods",
    kv_mods_summary: "{0}/{2} OK · {1} problemas",
    kv_issue: "Saída",
    kv_target_detected: "Destino detectado",
    label_java_picker: "Ambientes Java instalados",
    fix_apply_java: "Aplicar Java selecionado",
    fix_download_java: "Baixar Java {0} (Adoptium)",
    fix_ram: "Aumentar RAM para {0} MB",
    fix_ram_high: "Definir RAM como {0} MB",
    fix_reset_java: "Usar Java recomendado",
    fix_disable_mod: "Desativar {0}",
    fix_enable_mod: "Reativar {0}",
    fix_reinstall_mod: "Localizar e reinstalar para {0} {1}",
    fix_install_dep: "Instalar {0}",
    fix_installed_done: "Instalado",
    fix_switch_profile: "Mudar perfil para {0} {1}",
    fix_bulk_update: "Atualizar mods para {0} {1}",
    fix_bulk_confirm: "Atualizar {0} mod(s) e desativar {1}",
    fix_remove_jvm_flag: "Remover {0}",
    fix_clear_jvm_args: "Limpar argumentos JVM do perfil",
    fix_backup_config: "Redefinir configuração danificada ({0})",
    err_no_compatible_title: "Não foi possível encontrar uma versão compatível para {0}",
    err_no_compatible_body: "Modrinth e CurseForge não têm um arquivo compatível para {1} {2}. Desative aqui o mod dependente ou coloque a biblioteca manualmente na pasta mods.",
    err_action_failed_title: "Não foi possível concluir a correção",
    preview_title: "Plano de atualização para {0} {1}",
    preview_summary: "{0} mod(s) têm versões compatíveis disponíveis; {1} sem atualização serão desativados com segurança.",
    preview_none: "Não há mais atualizações compatíveis ou alterações.",
    step_identifying: "Verificando {0}...",
    step_searching: "Buscando {0} no Modrinth e CurseForge...",
    step_installing: "Instalando {0}...",
    step_checking_item: "Verificando {0} ({1}/{2})...",
    step_updating_item: "Atualizando {0} ({1}/{2})...",
    step_disabling_item: "Desativando {0} ({1}/{2})...",
    step_downloading_java: "Baixando Java {0} (Adoptium)...",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "{0} verificado: nenhum padrão de falha encontrado.",
    toast_fix_ram: "RAM definida como {0} MB para {1}.",
    toast_fix_java: "Java recomendado restaurado para {0}.",
    toast_applied_java: "Java personalizado definido para {0} ({1}).",
    toast_downloaded_java: "Java {0} ({1}) baixado. Clique em Aplicar Java selecionado para usá-lo.",
    toast_fix_jvm: "Argumentos JVM atualizados para {0}.",
    toast_fix_mod_off: "{0} desativado.",
    toast_fix_mod_on: "{0} reativado.",
    toast_reinstalled_mod: "{0} instalado (cópia de segurança do arquivo anterior criada).",
    toast_no_compatible_mod: "Nenhuma versão compatível encontrada para {0} ({1} {2}).",
    toast_installed_dep: "{0} instalado.",
    toast_switched_profile: "{0} alterado para {1} {2}.",
    toast_bulk_done: "{0} mod(s) atualizado(s) e {1} mod(s) incompatível(is) desativado(s).",
    toast_fix_config: "Configuração danificada movida para {0}.",
    toast_fix_failed: "Falha ao aplicar correção: {0}",
    toast_copied: "Resumo do diagnóstico copiado.",
    toast_no_crash_file: "Nenhum relatório de falha ou arquivo de log encontrado neste perfil.",
    no_profile: "Selecione um perfil primeiro.",
    applied_note: "Concluído",
    r_modpack_mismatch_t: "Modpack criado para {3} ({1} de {2} mods incompatíveis com {0})",
    r_modpack_mismatch_d: "Seu perfil está configurado para {0}, mas a maioria dos mods ativos é feita para {3}. Altere as configurações do perfil ou atualize os mods.",
    r_mod_loader_t: "Carregador incompatível em {0} (feito para {1}, perfil usa {2})",
    r_mod_loader_d: "O mod '{0}' foi feito para {1} e não pode ser carregado em {2}. Instale uma versão para {2} ou desative o mod.",
    r_mod_version_t: "Versão do Minecraft incompatível em {0} (requer {1}, perfil usa {2})",
    r_mod_version_d: "O mod '{0}' não oferece suporte ao Minecraft {2}. Instale uma versão compatível ou desative-o.",
    r_java_old_t: "Versão do Java antiga demais (requer Java {0})",
    r_java_old_d: "O Minecraft ou um mod requer Java {0} (versão do arquivo de classe {1}), mais recente que o ambiente ativo.",
    r_java_high_t: "Versão do Java recente demais para o Forge antigo",
    r_java_high_d: "Versões antigas do Forge precisam do Java 8 e falham com módulos de JDKs mais recentes.",
    r_java_openj9_t: "JVM OpenJ9 sem suporte detectada",
    r_java_openj9_d: "O Eclipse OpenJ9 causa falhas nos transformadores Mixin do Forge e Fabric. Troque para o Java HotSpot / Adoptium.",
    r_java_32bit_t: "JVM de 32 bits ou reserva de heap excessiva",
    r_java_32bit_d: "O Java não conseguiu reservar memória heap suficiente (JVM de 32 bits ou limite -Xmx excessivo).",
    r_jvm_flag_t: "Opção JVM não reconhecida: {0}",
    r_jvm_flag_d: "O Java rejeitou a opção de inicialização '{0}'.",
    r_oom_heap_t: "Memória insuficiente (Java Heap Space / limite de GC)",
    r_oom_heap_d: "A RAM alocada ({0} MB) se esgotou durante o carregamento ou jogo (RAM do sistema: {1} MB).",
    r_oom_direct_t: "Memória de buffer direto ou nativa esgotada",
    r_oom_native_t: "Memória nativa esgotada",
    r_oom_native_d: "Feche outros programas e verifique o arquivo de paginação. Aumentar o heap do Java pode piorar a situação.",
    r_disk_full_t: "Disco cheio",
    r_disk_full_d: "Libere espaço nas unidades do jogo e dos arquivos temporários e reinicie.",
    r_broken_archive_t: "ZIP ou JAR danificado",
    r_broken_archive_d: "Verifique o arquivo indicado no log. Baixe outra cópia e mantenha uma cópia de segurança do original.",
    r_native_library_t: "Falha ao carregar biblioteca nativa",
    r_native_library_d: "Verifique o nome da biblioteca no log, a arquitetura do Java e se o arquivo foi colocado em quarentena.",
    r_mod_conflict_t: "Mods conflitantes detectados ({0} e {1})",
    r_mod_conflict_d: "Os mods instalados declaram incompatibilidade entre si.",
    r_mod_missing_t: "Dependência de mod ausente ou incompatível ({0} -> {1})",
    r_mod_missing_d: "O mod '{0}' não pode iniciar sem a biblioteca obrigatória '{1}'. Instale-a automaticamente ou desative o mod.",
    r_loader_ver_t: "Versão de {0} antiga demais (requer {1}, instalada {2})",
    r_loader_ver_d: "Os mods ({0}) precisam de uma versão mais recente de {1}. Atualize o carregador nas configurações do perfil ou desative esses mods.",
    r_mod_fabric_sub_t: "O mod '{0}' é incompatível com a Fabric API instalada",
    r_mod_fabric_sub_d: "O mod '{0}' requer o módulo '{1}' da Fabric API, que não está disponível na sua versão atual da Fabric API para Minecraft {2}. Atualize ou desative '{0}'.",
    r_mod_dup_t: "Mod duplicado instalado ({0})",
    r_mod_dup_d: "Vários arquivos oferecem o mesmo ID de mod na pasta mods.",
    r_mod_config_t: "Arquivo de configuração de mod corrompido ({0})",
    r_mod_config_d: "O NightConfig ou o carregador falhou ao interpretar o arquivo de configuração '{0}'.",
    r_mod_mixin_t: "Falha de mod ou injeção Mixin ({0})",
    r_mod_mixin_d: "A transformação do código ou a inicialização falhou dentro de um mod.",
    r_optifine_t: "OptiFine incompatível com o carregador atual ou mods",
    r_optifine_d: "OptiFine entra em conflito com NeoForge, serviços modernos do Forge ou mods de renderização Sodium/Iris.",
    r_gl_driver_t: "Falha do OpenGL, driver gráfico ou sobreposição",
    r_gl_driver_d: "LWJGL/GLFW não conseguiu criar um contexto OpenGL ou falhou no driver da GPU ou no software de sobreposição.",
    r_unknown_t: "Encerramento inesperado do jogo (código {0})",
    r_unknown_d: "O jogo encerrou com erro sem um padrão conhecido. Confira as principais linhas do log abaixo.",
    mode_ai: "IA",
    mode_offline: "Offline (alfa inicial)",
    ai_card_title: "Diagnóstico por IA",
    ai_loading: "Analisando relatório de falha e lista de mods...",
    ai_confidence_high: "Confiança alta",
    ai_confidence_medium: "Confiança média",
    ai_confidence_low: "Confiança baixa",
    ai_no_actions: "Nenhuma correção automática sugerida. Confira as regras offline ou os detalhes do log.",
    ai_consent_title: "Ativar análise opcional de falhas por IA?",
    ai_consent_desc: "Envia o trecho final do log, higienizado (máx. 8 KB), a lista de mods e metadados da versão para cf-curseforge-proxy.elijahsydorenko.workers.dev. Caminhos, tokens, e-mails e endereços IP são removidos antes do envio.",
    ai_consent_enable: "Ativar IA",
    ai_consent_decline: "Continuar offline",
    fix_update_loader: "Atualizar {0} para a versão mais recente",
    fix_use_java: "Usar Java {0}",
    toast_updated_loader: "Carregador {0} atualizado para {1} (mais recente).",
    fix_update_mod: "Atualizar {0}",
    card_fixes_title: "Correções recomendadas",
    btn_apply_all: "Aplicar todas as correções ({0})",
    btn_fix_all: "Corrigir tudo",
    btn_copy_short: "Copiar",
    step_apply_all: "Aplicando correções ({0}/{1})...",
    toast_apply_all_done: "{0} correção(ões) aplicada(s).",
    fix_done_badge: "Concluído"
  },
  pl: {
    nav_title: "Crash Doctor",
    tab_title: "Diagnostyka",
    heading_sub: "Analiza przyczyn awarii i pomoc w ich usuwaniu.",
    empty_title: "Nie wykryto jeszcze awarii",
    empty_desc: "Gdy profil zakończy działanie z błędem, Crash Doctor sprawdzi tutaj raporty awarii, logi, Javę i zainstalowane mody.",
    btn_scan_selected: "Sprawdź wybrany profil",
    btn_scan_this: "Sprawdź logi ponownie",
    btn_open_modal: "Otwórz okno diagnostyki",
    btn_launch_again: "Uruchom profil ponownie",
    btn_copy_summary: "Kopiuj podsumowanie",
    btn_open_crash_file: "Otwórz raport awarii",
    btn_open_crash: "Otwórz folder crash-reports",
    btn_open_mods: "Otwórz mody",
    btn_open_settings: "Ustawienia profilu",
    btn_open_logs: "Otwórz logi",
    btn_open_config: "Otwórz folder config",
    btn_close: "Zamknij",
    btn_cancel: "Anuluj",
    badge_exit: "Kod zakończenia: {0}",
    status_mod_loading_open: "Błąd ładowania modów w działającej grze",
    status_mod_loading_error: "Błąd ładowania modów",
    badge_no_errors: "Nie rozpoznano wzorca błędu krytycznego",
    card_causes: "Wykryte przyczyny i rozwiązania",
    card_applied: "Wprowadzone zmiany",
    card_summary: "Podsumowanie",
    card_evidence: "Wykryte problemy",
    no_causes_desc: "W ostatnich logach nie znaleziono znanych sygnatur awarii. Sprawdź poniższe szczegóły lub otwórz pełny raport.",
    kv_profile: "Profil",
    kv_version: "Wersja",
    kv_mods: "Mody",
    kv_mods_summary: "{0}/{2} OK · problemy: {1}",
    kv_issue: "Zakończenie",
    kv_target_detected: "Wykryty cel",
    label_java_picker: "Zainstalowane środowiska Java",
    fix_apply_java: "Zastosuj wybraną Javę",
    fix_download_java: "Pobierz Javę {0} (Adoptium)",
    fix_ram: "Zwiększ RAM do {0} MB",
    fix_ram_high: "Ustaw RAM na {0} MB",
    fix_reset_java: "Użyj zalecanej Javy",
    fix_disable_mod: "Wyłącz {0}",
    fix_enable_mod: "Włącz ponownie {0}",
    fix_reinstall_mod: "Znajdź i zainstaluj ponownie dla {0} {1}",
    fix_install_dep: "Zainstaluj {0}",
    fix_installed_done: "Zainstalowano",
    fix_switch_profile: "Przełącz profil na {0} {1}",
    fix_bulk_update: "Zaktualizuj mody dla {0} {1}",
    fix_bulk_confirm: "Zaktualizuj mody ({0}) i wyłącz {1}",
    fix_remove_jvm_flag: "Usuń {0}",
    fix_clear_jvm_args: "Wyczyść argumenty JVM profilu",
    fix_backup_config: "Zresetuj uszkodzony plik konfiguracyjny ({0})",
    err_no_compatible_title: "Nie znaleziono zgodnej wersji dla {0}",
    err_no_compatible_body: "Modrinth i CurseForge nie mają pasującego archiwum dla {1} {2}. Wyłącz tutaj zależny mod lub ręcznie umieść bibliotekę w folderze mods.",
    err_action_failed_title: "Nie udało się zastosować poprawki",
    preview_title: "Plan aktualizacji dla {0} {1}",
    preview_summary: "Mody z dostępną zgodną wersją: {0}; mody bez aktualizacji ({1}) zostaną bezpiecznie wyłączone.",
    preview_none: "Brak dalszych zgodnych aktualizacji lub zmian.",
    step_identifying: "Sprawdzanie {0}...",
    step_searching: "Wyszukiwanie {0} w Modrinth i CurseForge...",
    step_installing: "Instalowanie {0}...",
    step_checking_item: "Sprawdzanie {0} ({1}/{2})...",
    step_updating_item: "Aktualizowanie {0} ({1}/{2})...",
    step_disabling_item: "Wyłączanie {0} ({1}/{2})...",
    step_downloading_java: "Pobieranie Javy {0} (Adoptium)...",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "Sprawdzono {0}: nie znaleziono sygnatury awarii.",
    toast_fix_ram: "Ustawiono RAM na {0} MB dla {1}.",
    toast_fix_java: "Przywrócono zalecaną Javę dla {0}.",
    toast_applied_java: "Ustawiono własną Javę dla {0} ({1}).",
    toast_downloaded_java: "Pobrano Javę {0} ({1}). Kliknij „Zastosuj wybraną Javę”, aby jej użyć.",
    toast_fix_jvm: "Zaktualizowano argumenty JVM dla {0}.",
    toast_fix_mod_off: "Wyłączono {0}.",
    toast_fix_mod_on: "Ponownie włączono {0}.",
    toast_reinstalled_mod: "Zainstalowano {0} (utworzono kopię poprzedniego pliku).",
    toast_no_compatible_mod: "Nie znaleziono zgodnej wersji dla {0} ({1} {2}).",
    toast_installed_dep: "Zainstalowano {0}.",
    toast_switched_profile: "Przełączono {0} na {1} {2}.",
    toast_bulk_done: "Zaktualizowano mody ({0}) i wyłączono niezgodne mody ({1}).",
    toast_fix_config: "Przeniesiono uszkodzoną konfigurację do {0}.",
    toast_fix_failed: "Nie udało się zastosować poprawki: {0}",
    toast_copied: "Skopiowano podsumowanie diagnostyki.",
    toast_no_crash_file: "W tym profilu nie znaleziono raportu awarii ani pliku logu.",
    no_profile: "Najpierw wybierz profil.",
    applied_note: "Gotowe",
    r_modpack_mismatch_t: "Modpack dla {3} ({1} z {2} modów jest niezgodnych z {0})",
    r_modpack_mismatch_d: "Profil jest ustawiony na {0}, lecz większość włączonych modów jest przeznaczona dla {3}. Zmień ustawienia profilu lub zaktualizuj mody.",
    r_mod_loader_t: "Niewłaściwy loader w {0} (dla {1}, profil używa {2})",
    r_mod_loader_d: "Mod „{0}” jest przeznaczony dla {1} i nie może działać na {2}. Zainstaluj wersję dla {2} lub wyłącz mod.",
    r_mod_version_t: "Niezgodna wersja Minecrafta w {0} (wymaga {1}, profil ma {2})",
    r_mod_version_d: "Mod „{0}” nie obsługuje Minecrafta {2}. Zainstaluj zgodną wersję lub wyłącz mod.",
    r_java_old_t: "Zbyt stara wersja Javy (wymagana Java {0})",
    r_java_old_d: "Minecraft lub mod wymaga Javy {0} (wersja pliku klasowego {1}), nowszej niż aktywne środowisko.",
    r_java_high_t: "Zbyt nowa wersja Javy dla starszego Forge",
    r_java_high_d: "Starsze wersje Forge wymagają Javy 8 i nie działają z modułami nowszego JDK.",
    r_java_openj9_t: "Wykryto nieobsługiwaną JVM OpenJ9",
    r_java_openj9_d: "Eclipse OpenJ9 zakłóca transformacje Mixin w Forge i Fabric. Przełącz się na Javę HotSpot / Adoptium.",
    r_java_32bit_t: "32-bitowa JVM lub zbyt duża zarezerwowana sterta",
    r_java_32bit_d: "Java nie mogła zarezerwować wystarczającej pamięci sterty (32-bitowa JVM lub zbyt wysoki limit -Xmx).",
    r_jvm_flag_t: "Nierozpoznana flaga JVM: {0}",
    r_jvm_flag_d: "Java odrzuciła opcję uruchamiania „{0}”.",
    r_oom_heap_t: "Brak pamięci (Java Heap Space / limit GC)",
    r_oom_heap_d: "Przydzielona pamięć RAM ({0} MB) wyczerpała się podczas ładowania lub gry (RAM systemu: {1} MB).",
    r_oom_direct_t: "Wyczerpano pamięć bufora bezpośredniego lub natywną",
    r_oom_native_t: "Wyczerpano pamięć natywną",
    r_oom_native_d: "Zamknij inne programy i sprawdź plik stronicowania. Zwiększenie sterty Javy może pogorszyć sytuację.",
    r_disk_full_t: "Brak miejsca na dysku",
    r_disk_full_d: "Zwolnij miejsce na dysku gry i plików tymczasowych, a następnie uruchom ponownie.",
    r_broken_archive_t: "Uszkodzony plik ZIP lub JAR",
    r_broken_archive_d: "Sprawdź plik wskazany w logu. Pobierz nową kopię i zachowaj kopię zapasową oryginału.",
    r_native_library_t: "Nie udało się załadować biblioteki natywnej",
    r_native_library_d: "Sprawdź nazwę biblioteki w logu, architekturę Javy i czy plik trafił do kwarantanny.",
    r_mod_conflict_t: "Wykryto konflikt modów ({0} i {1})",
    r_mod_conflict_d: "Zainstalowane mody deklarują wzajemną niezgodność.",
    r_mod_missing_t: "Brakująca lub niezgodna zależność moda ({0} -> {1})",
    r_mod_missing_d: "Mod „{0}” nie uruchomi się bez wymaganej biblioteki „{1}”. Zainstaluj ją automatycznie lub wyłącz mod.",
    r_loader_ver_t: "Zbyt stara wersja {0} (wymagana {1}, zainstalowana {2})",
    r_loader_ver_d: "Mody ({0}) wymagają nowszej wersji {1}. Zaktualizuj loader w ustawieniach profilu lub wyłącz te mody.",
    r_mod_fabric_sub_t: "Mod „{0}” jest niezgodny z zainstalowanym Fabric API",
    r_mod_fabric_sub_d: "Mod „{0}” wymaga modułu Fabric API „{1}”, którego nie zawiera obecna wersja Fabric API dla Minecrafta {2}. Zaktualizuj lub wyłącz „{0}”.",
    r_mod_dup_t: "Zainstalowano duplikat moda ({0})",
    r_mod_dup_d: "W folderze mods znajduje się kilka plików o tym samym identyfikatorze moda.",
    r_mod_config_t: "Uszkodzony plik konfiguracyjny moda ({0})",
    r_mod_config_d: "NightConfig lub loader nie mógł odczytać pliku konfiguracyjnego „{0}”.",
    r_mod_mixin_t: "Awaria moda lub błąd wstrzykiwania Mixin ({0})",
    r_mod_mixin_d: "Transformacja kodu lub inicjalizacja wewnątrz moda nie powiodła się.",
    r_optifine_t: "OptiFine niezgodny z bieżącym loaderem lub modami",
    r_optifine_d: "OptiFine koliduje z NeoForge, nowszymi usługami Forge lub modami renderowania Sodium/Iris.",
    r_gl_driver_t: "Błąd OpenGL, sterownika graficznego lub nakładki",
    r_gl_driver_d: "LWJGL/GLFW nie utworzył kontekstu OpenGL lub wystąpiła awaria sterownika GPU albo nakładki.",
    r_unknown_t: "Nieoczekiwane zakończenie gry (kod {0})",
    r_unknown_d: "Gra zakończyła się błędem bez znanej sygnatury. Sprawdź najważniejsze linie logu poniżej.",
    mode_ai: "AI",
    mode_offline: "Offline (wczesna alfa)",
    ai_card_title: "Diagnostyka AI",
    ai_loading: "Analizowanie raportu awarii i listy modów...",
    ai_confidence_high: "Wysoka pewność",
    ai_confidence_medium: "Średnia pewność",
    ai_confidence_low: "Niska pewność",
    ai_no_actions: "Nie zaproponowano automatycznych poprawek. Sprawdź reguły offline lub szczegóły logu.",
    ai_consent_title: "Włączyć opcjonalną analizę awarii przez AI?",
    ai_consent_desc: "Wysyła oczyszczony fragment końcowy logu (maks. 8 KB), listę modów i metadane wersji do cf-curseforge-proxy.elijahsydorenko.workers.dev. Ścieżki, tokeny, adresy e-mail i IP są wcześniej usuwane.",
    ai_consent_enable: "Włącz AI",
    ai_consent_decline: "Pozostań offline",
    fix_update_loader: "Zaktualizuj {0} do najnowszej wersji",
    fix_use_java: "Użyj Javy {0}",
    toast_updated_loader: "Zaktualizowano loader {0} do {1} (najnowszej wersji).",
    fix_update_mod: "Zaktualizuj {0}",
    card_fixes_title: "Zalecane poprawki",
    btn_apply_all: "Zastosuj wszystkie poprawki ({0})",
    btn_fix_all: "Napraw wszystko",
    btn_copy_short: "Kopiuj",
    step_apply_all: "Stosowanie poprawek ({0}/{1})...",
    toast_apply_all_done: "Liczba zastosowanych poprawek: {0}.",
    fix_done_badge: "Gotowe"
  },
  es: {
    nav_title: "Crash Doctor",
    tab_title: "Diagnóstico",
    heading_sub: "Causas del fallo y pasos para resolverlo.",
    empty_title: "Aún no se han detectado fallos",
    empty_desc: "Cuando un perfil se cierra con un error, Crash Doctor revisa sus informes, registros, versión de Java y mods.",
    btn_scan_selected: "Inspeccionar el perfil seleccionado",
    btn_scan_this: "Volver a revisar los registros",
    btn_open_modal: "Abrir el diagnóstico",
    btn_launch_again: "Reiniciar el perfil",
    btn_copy_summary: "Copiar resumen",
    btn_open_crash_file: "Abrir informe de fallo",
    btn_open_crash: "Abrir crash-reports",
    btn_open_mods: "Abrir mods",
    btn_open_settings: "Ajustes del perfil",
    btn_open_logs: "Abrir registros",
    btn_open_config: "Abrir carpeta de configuración",
    btn_close: "Cerrar",
    btn_cancel: "Cancelar",
    badge_exit: "Código de salida: {0}",
    status_mod_loading_open: "Error al cargar mods con el juego abierto",
    status_mod_loading_error: "Error al cargar mods",
    badge_no_errors: "No se reconoció ningún fallo fatal",
    card_causes: "Causas y soluciones",
    card_applied: "Cambios realizados",
    card_summary: "Resumen",
    card_evidence: "Problemas detectados",
    no_causes_desc: "Los registros recientes no contienen ningún fallo conocido. Consulta los detalles o abre el informe completo.",
    kv_profile: "Perfil",
    kv_version: "Versión",
    kv_mods: "Mods",
    kv_mods_summary: "{0}/{2} correctos · {1} problemas",
    kv_issue: "Salida",
    kv_target_detected: "Destino detectado",
    label_java_picker: "Versiones de Java instaladas",
    fix_apply_java: "Aplicar la versión de Java seleccionada",
    fix_download_java: "Descargar Java {0} (Adoptium)",
    fix_ram: "Aumentar la RAM a {0} MB",
    fix_ram_high: "Asignar {0} MB de RAM",
    fix_reset_java: "Usar la versión recomendada de Java",
    fix_disable_mod: "Desactivar {0}",
    fix_enable_mod: "Volver a activar {0}",
    fix_reinstall_mod: "Buscar y reinstalar para {0} {1}",
    fix_install_dep: "Instalar {0}",
    fix_installed_done: "Instalado",
    fix_switch_profile: "Cambiar el perfil a {0} {1}",
    fix_bulk_update: "Actualizar los mods para {0} {1}",
    fix_bulk_confirm: "Actualizar {0} mods y desactivar {1}",
    fix_remove_jvm_flag: "Quitar {0}",
    fix_clear_jvm_args: "Borrar los argumentos de la JVM del perfil",
    fix_backup_config: "Restablecer la configuración dañada ({0})",
    err_no_compatible_title: "No se encontró una versión compatible de {0}",
    err_no_compatible_body: "Modrinth y CurseForge no tienen un archivo para {1} {2}. Desactiva el mod que lo necesita o coloca la biblioteca en la carpeta mods.",
    err_action_failed_title: "No se pudo aplicar la solución",
    preview_title: "Plan de actualización para {0} {1}",
    preview_summary: "Hay versiones compatibles para {0} mods. Se desactivarán los {1} restantes para evitar errores.",
    preview_none: "No quedan actualizaciones compatibles ni cambios pendientes.",
    step_identifying: "Comprobando {0}…",
    step_searching: "Buscando {0} en Modrinth y CurseForge…",
    step_installing: "Instalando {0}…",
    step_checking_item: "Comprobando {0} ({1}/{2})…",
    step_updating_item: "Actualizando {0} ({1}/{2})…",
    step_disabling_item: "Desactivando {0} ({1}/{2})…",
    step_downloading_java: "Descargando Java {0} (Adoptium)…",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "Se revisó {0}: no se reconoció ningún fallo.",
    toast_fix_ram: "Se asignaron {0} MB de RAM a {1}.",
    toast_fix_java: "{0} vuelve a usar la versión recomendada de Java.",
    toast_applied_java: "Se asignó una versión personalizada de Java a {0} ({1}).",
    toast_downloaded_java: "Se descargó Java {0} ({1}). Aplica la versión seleccionada para usarla.",
    toast_fix_jvm: "Se actualizaron los argumentos de la JVM de {0}.",
    toast_fix_mod_off: "Se desactivó {0}.",
    toast_fix_mod_on: "Se volvió a activar {0}.",
    toast_reinstalled_mod: "Se instaló {0} y se guardó una copia del archivo anterior.",
    toast_no_compatible_mod: "No hay una versión compatible de {0} para {1} {2}.",
    toast_installed_dep: "Se instaló {0}.",
    toast_switched_profile: "Se cambió {0} a {1} {2}.",
    toast_bulk_done: "Se actualizaron {0} mods y se desactivaron {1} incompatibles.",
    toast_fix_config: "La configuración dañada se trasladó a {0}.",
    toast_fix_failed: "No se pudo aplicar la solución: {0}",
    toast_copied: "Se copió el resumen del diagnóstico.",
    toast_no_crash_file: "No se encontró ningún informe de fallo ni registro en este perfil.",
    no_profile: "Selecciona primero un perfil.",
    applied_note: "Hecho",
    r_modpack_mismatch_t: "Paquete creado para {3}: {1} de {2} mods no son compatibles con {0}",
    r_modpack_mismatch_d: "El perfil usa {0}, pero la mayoría de los mods activos son para {3}. Cambia el perfil o actualiza los mods.",
    r_mod_loader_t: "Cargador incorrecto en {0}: requiere {1}, pero el perfil usa {2}",
    r_mod_loader_d: "«{0}» está diseñado para {1} y no funciona en {2}. Instala una versión para {2} o desactiva el mod.",
    r_mod_version_t: "Versión incompatible de Minecraft en {0}: requiere {1} y el perfil usa {2}",
    r_mod_version_d: "«{0}» no admite Minecraft {2}. Instala una versión compatible o desactiva el mod.",
    r_java_old_t: "Java es demasiado antiguo: se requiere Java {0}",
    r_java_old_d: "Minecraft o un mod requiere Java {0} (versión de clase {1}), más reciente que la instalada.",
    r_java_high_t: "Java es demasiado reciente para esta versión antigua de Forge",
    r_java_high_d: "Las versiones antiguas de Forge necesitan Java 8 y fallan con los módulos de los JDK posteriores.",
    r_java_openj9_t: "Se detectó una JVM OpenJ9 no compatible",
    r_java_openj9_d: "Eclipse OpenJ9 interfiere con los transformadores Mixin de Forge y Fabric. Usa Java HotSpot o Adoptium.",
    r_java_32bit_t: "JVM de 32 bits o memoria reservada insuficiente",
    r_java_32bit_d: "Java no pudo reservar suficiente memoria: puede que la JVM sea de 32 bits o que -Xmx sea demasiado alto.",
    r_jvm_flag_t: "Opción de la JVM desconocida: {0}",
    r_jvm_flag_d: "Java rechazó la opción «{0}» al iniciarse.",
    r_oom_heap_t: "Memoria agotada en Java (heap o límite de GC)",
    r_oom_heap_d: "Se agotó la memoria asignada ({0} MB) durante la carga o la partida. RAM del sistema: {1} MB.",
    r_oom_direct_t: "Memoria directa o nativa agotada",
    r_oom_native_t: "Memoria nativa agotada",
    r_oom_native_d: "Cierra otros programas y revisa el archivo de paginación. Aumentar la memoria heap de Java puede empeorarlo.",
    r_disk_full_t: "Disco lleno",
    r_disk_full_d: "Libera espacio en las unidades del juego y de los archivos temporales, y reinicia el juego.",
    r_broken_archive_t: "Archivo ZIP o JAR dañado",
    r_broken_archive_d: "Comprueba el archivo indicado en el registro. Descarga otra copia y conserva el original.",
    r_native_library_t: "No se pudo cargar una biblioteca nativa",
    r_native_library_d: "Comprueba el nombre de la biblioteca en el registro, la arquitectura de Java y si el archivo está en cuarentena.",
    r_mod_conflict_t: "Mods en conflicto: {0} y {1}",
    r_mod_conflict_d: "Los mods instalados declaran que son incompatibles entre sí.",
    r_mod_missing_t: "Dependencia ausente o incompatible: {0} necesita {1}",
    r_mod_missing_d: "«{0}» necesita la biblioteca «{1}» para iniciarse. Instálala automáticamente o desactiva el mod.",
    r_loader_ver_t: "{0} es demasiado antiguo: se requiere {1} y está instalado {2}",
    r_loader_ver_d: "Los mods ({0}) necesitan una versión más reciente de {1}. Actualiza el cargador en los ajustes del perfil o desactiva esos mods.",
    r_mod_fabric_sub_t: "«{0}» no es compatible con la versión instalada de Fabric API",
    r_mod_fabric_sub_d: "«{0}» necesita el módulo «{1}», que no incluye tu Fabric API para Minecraft {2}. Actualiza o desactiva «{0}».",
    r_mod_dup_t: "Mod instalado más de una vez: {0}",
    r_mod_dup_d: "Hay varios archivos con el mismo identificador de mod en la carpeta mods.",
    r_mod_config_t: "Archivo de configuración dañado: {0}",
    r_mod_config_d: "NightConfig o el cargador no pudo interpretar la configuración «{0}».",
    r_mod_mixin_t: "Fallo del mod o de la inyección Mixin: {0}",
    r_mod_mixin_d: "Falló la transformación o la inicialización del código de un mod.",
    r_optifine_t: "OptiFine no es compatible con el cargador o los mods actuales",
    r_optifine_d: "OptiFine entra en conflicto con NeoForge, los servicios modernos de Forge o los mods gráficos Sodium e Iris.",
    r_gl_driver_t: "Fallo de OpenGL, del controlador gráfico o de una superposición",
    r_gl_driver_d: "LWJGL/GLFW no pudo crear un contexto OpenGL o falló en el controlador gráfico o en una superposición.",
    r_unknown_t: "El juego se cerró inesperadamente (código {0})",
    r_unknown_d: "El juego se cerró con un error desconocido. Consulta las líneas del registro que aparecen a continuación.",
    mode_ai: "IA",
    mode_offline: "Sin conexión (versión alfa inicial)",
    ai_card_title: "Diagnóstico con IA",
    ai_loading: "Analizando el informe y la lista de mods…",
    ai_confidence_high: "Confianza alta",
    ai_confidence_medium: "Confianza media",
    ai_confidence_low: "Confianza baja",
    ai_no_actions: "No se sugieren correcciones automáticas. Consulta las reglas sin conexión o el registro.",
    ai_consent_title: "¿Activar el análisis opcional de fallos con IA?",
    ai_consent_desc: "Envía el final del registro (hasta 8 KB), la lista de mods y los datos de versión a cf-curseforge-proxy.elijahsydorenko.workers.dev. Antes se eliminan rutas, tokens, correos y direcciones IP.",
    ai_consent_enable: "Activar IA",
    ai_consent_decline: "Seguir sin conexión",
    fix_update_loader: "Actualizar {0} a la última versión",
    fix_use_java: "Usar Java {0}",
    toast_updated_loader: "Se actualizó el cargador {0} a {1}, la última versión.",
    fix_update_mod: "Actualizar {0}",
    card_fixes_title: "Soluciones recomendadas",
    btn_apply_all: "Aplicar todas las soluciones ({0})",
    btn_fix_all: "Corregir todo",
    btn_copy_short: "Copiar",
    step_apply_all: "Aplicando soluciones ({0}/{1})…",
    toast_apply_all_done: "Soluciones aplicadas: {0}.",
    fix_done_badge: "Hecho"
  },
  en: {
    nav_title: "Crash Doctor",
    tab_title: "Diagnostics",
    heading_sub: "Crash root-cause analysis and guided recovery.",
    empty_title: "No crashes detected yet",
    empty_desc: "When a profile exits with an error, Crash Doctor inspects crash reports, logs, Java, and installed mods here.",
    btn_scan_selected: "Inspect selected profile",
    btn_scan_this: "Re-scan logs",
    btn_open_modal: "Open diagnostic window",
    btn_launch_again: "Relaunch profile",
    btn_copy_summary: "Copy summary",
    btn_open_crash_file: "Open crash report",
    btn_open_crash: "Open crash-reports",
    btn_open_mods: "Open Mods",
    btn_open_settings: "Profile settings",
    btn_open_logs: "Open Logs",
    btn_open_config: "Open config folder",
    btn_close: "Close",
    btn_cancel: "Cancel",
    badge_exit: "Exit code: {0}",
    status_mod_loading_open: "Mod loading error in open game",
    status_mod_loading_error: "Mod loading error",
    badge_no_errors: "No fatal pattern matched",
    card_causes: "Detected causes & fixes",
    card_applied: "Changes made",
    card_summary: "Summary",
    card_evidence: "Detected issues",
    no_causes_desc: "No known failure signatures appeared in recent logs. Review the details below or open the full report.",
    kv_profile: "Profile",
    kv_version: "Version",
    kv_mods: "Mods",
    kv_mods_summary: "{0}/{2} OK · {1} issues",
    kv_issue: "Exit",
    kv_target_detected: "Detected target",
    label_java_picker: "Installed Java runtimes",
    fix_apply_java: "Apply selected Java",
    fix_download_java: "Download Java {0} (Adoptium)",
    fix_ram: "Increase RAM to {0} MB",
    fix_ram_high: "Set RAM to {0} MB",
    fix_reset_java: "Use Recommended Java",
    fix_disable_mod: "Disable {0}",
    fix_enable_mod: "Re-enable {0}",
    fix_reinstall_mod: "Find & reinstall for {0} {1}",
    fix_install_dep: "Install {0}",
    fix_installed_done: "Installed",
    fix_switch_profile: "Switch profile to {0} {1}",
    fix_bulk_update: "Update mods for {0} {1}",
    fix_bulk_confirm: "Update {0} mod(s) & disable {1}",
    fix_remove_jvm_flag: "Remove {0}",
    fix_clear_jvm_args: "Clear profile JVM arguments",
    fix_backup_config: "Reset broken config ({0})",
    err_no_compatible_title: "Could not find a compatible build for {0}",
    err_no_compatible_body: "Modrinth and CurseForge do not have a matching archive for {1} {2}. Disable the dependent mod here or place the library manually in the mods folder.",
    err_action_failed_title: "Could not complete fix",
    preview_title: "Update Plan for {0} {1}",
    preview_summary: "{0} mod(s) have compatible builds ready; {1} without an update will be safely disabled.",
    preview_none: "No compatible updates or changes remain.",
    step_identifying: "Checking {0}...",
    step_searching: "Searching Modrinth & CurseForge for {0}...",
    step_installing: "Installing {0}...",
    step_checking_item: "Checking {0} ({1}/{2})...",
    step_updating_item: "Updating {0} ({1}/{2})...",
    step_disabling_item: "Disabling {0} ({1}/{2})...",
    step_downloading_java: "Downloading Java {0} (Adoptium)...",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "Checked {0}: no crash signature found.",
    toast_fix_ram: "Updated RAM to {0} MB for {1}.",
    toast_fix_java: "Switched {0} back to Recommended Java.",
    toast_applied_java: "Set custom Java for {0} ({1}).",
    toast_downloaded_java: "Downloaded Java {0} ({1}). Click Apply selected Java to use it.",
    toast_fix_jvm: "Updated JVM arguments for {0}.",
    toast_fix_mod_off: "Disabled {0}.",
    toast_fix_mod_on: "Re-enabled {0}.",
    toast_reinstalled_mod: "Installed {0} (previous file backed up).",
    toast_no_compatible_mod: "No compatible release found for {0} ({1} {2}).",
    toast_installed_dep: "Installed {0}.",
    toast_switched_profile: "Switched {0} to {1} {2}.",
    toast_bulk_done: "Updated {0} mod(s) and disabled {1} incompatible mod(s).",
    toast_fix_config: "Moved broken config to {0}.",
    toast_fix_failed: "Failed to apply fix: {0}",
    toast_copied: "Diagnostic summary copied.",
    toast_no_crash_file: "No crash report or log file found inside this profile.",
    no_profile: "Select a profile first.",
    applied_note: "Done",

    r_modpack_mismatch_t: "Modpack built for {3} ({1} of {2} mods incompatible with {0})",
    r_modpack_mismatch_d: "Your profile is set to {0}, while most enabled mods target {3}. Switch the profile settings or update the mods to match.",
    r_mod_loader_t: "Wrong loader in {0} (targets {1}, profile uses {2})",
    r_mod_loader_d: "'{0}' is built for {1} and cannot load on {2}. Install a {2} version or disable the mod.",
    r_mod_version_t: "Incompatible Minecraft version in {0} (requires {1}, profile has {2})",
    r_mod_version_d: "'{0}' does not support Minecraft {2}. Install a compatible build or disable the mod.",
    r_java_old_t: "Java version is too old (requires Java {0})",
    r_java_old_d: "Minecraft or a mod requires Java {0} (class file version {1}), which is newer than the active runtime.",
    r_java_high_t: "Java version is too new for legacy Forge",
    r_java_high_d: "Legacy Forge builds require Java 8 and fail on newer JDK modules.",
    r_java_openj9_t: "Unsupported OpenJ9 JVM detected",
    r_java_openj9_d: "Eclipse OpenJ9 breaks Forge and Fabric Mixin transformers. Switch to HotSpot / Adoptium Java.",
    r_java_32bit_t: "32-bit JVM or reserved heap overflow",
    r_java_32bit_d: "Java could not reserve enough heap memory (32-bit JVM or excessive -Xmx limit).",
    r_jvm_flag_t: "Unrecognized JVM flag: {0}",
    r_jvm_flag_d: "Java rejected launch option '{0}' on startup.",
    r_oom_heap_t: "Out of memory (Java Heap Space / GC limit)",
    r_oom_heap_d: "Allocated RAM ({0} MB) ran out during loading or play (system RAM: {1} MB).",
    r_oom_direct_t: "Direct buffer / native memory exhausted",
    r_oom_native_t: "Native memory exhausted",
    r_oom_native_d: "Close other programs and check the paging file. Increasing the Java heap can make this worse.",
    r_disk_full_t: "Disk full",
    r_disk_full_d: "Free space on the game and temporary drives, then restart.",
    r_broken_archive_t: "Damaged ZIP or JAR",
    r_broken_archive_d: "Check the file named in the log. Download a fresh copy and keep a backup of the original.",
    r_native_library_t: "Native library failed to load",
    r_native_library_d: "Check the library name in the log, the Java architecture and whether the file was quarantined.",
    r_mod_conflict_t: "Conflicting mods detected ({0} vs {1})",
    r_mod_conflict_d: "Installed mods declare an explicit incompatibility with each other.",
    r_mod_missing_t: "Missing or incompatible mod dependency ({0} -> {1})",
    r_mod_missing_d: "'{0}' cannot start without required library '{1}'. Install it automatically or disable the mod.",
    r_loader_ver_t: "{0} version is too old (requires {1}, installed {2})",
    r_loader_ver_d: "Mods ({0}) require a newer {1} build. Update the loader version in Profile settings or disable those mods.",
    r_mod_fabric_sub_t: "'{0}' is incompatible with the installed Fabric API",
    r_mod_fabric_sub_d: "'{0}' requires Fabric API module '{1}', which is not provided by your current Fabric API build for Minecraft {2}. Update or disable '{0}'.",
    r_mod_dup_t: "Duplicate mod installed ({0})",
    r_mod_dup_d: "Multiple files provide the same mod ID in the mods folder.",
    r_mod_config_t: "Corrupted mod config file ({0})",
    r_mod_config_d: "NightConfig / loader failed parsing configuration file '{0}'.",
    r_mod_mixin_t: "Mod crash or Mixin injection failure ({0})",
    r_mod_mixin_d: "Code transformation or initialization failed inside a mod.",
    r_optifine_t: "OptiFine incompatible with current loader or mods",
    r_optifine_d: "OptiFine conflicts with NeoForge, modern Forge services, or Sodium/Iris rendering mods.",
    r_gl_driver_t: "OpenGL / Graphics driver or overlay failure",
    r_gl_driver_d: "LWJGL/GLFW failed creating an OpenGL context or crashed in GPU driver / overlay software.",
    r_unknown_t: "Unexpected game exit (code {0})",
    r_unknown_d: "Game closed with an error without a known signature. Review key log lines below.",
    mode_ai: "AI",
    mode_offline: "Offline (Very alpha)",
    ai_card_title: "AI Diagnosis",
    ai_loading: "Analyzing crash report and mod list...",
    ai_confidence_high: "High confidence",
    ai_confidence_medium: "Medium confidence",
    ai_confidence_low: "Low confidence",
    ai_no_actions: "No automatic fixes suggested. Review offline rules or log details.",
    ai_consent_title: "Enable optional AI crash analysis?",
    ai_consent_desc: "Sends a sanitized log tail (max 8 KB), mod list, and version metadata to cf-curseforge-proxy.elijahsydorenko.workers.dev. Paths, tokens, emails, and IPs are stripped first.",
    ai_consent_enable: "Enable AI",
    ai_consent_decline: "Stay offline",
    fix_update_loader: "Update {0} to latest",
    fix_use_java: "Use Java {0}",
    toast_updated_loader: "Updated {0} loader to {1} (latest).",
    fix_update_mod: "Update {0}",
    card_fixes_title: "Recommended fixes",
    btn_apply_all: "Apply all fixes ({0})",
    btn_fix_all: "Fix All",
    btn_copy_short: "Copy",
    step_apply_all: "Applying fixes ({0}/{1})...",
    toast_apply_all_done: "Applied {0} fix(es).",
    fix_done_badge: "Done"
  },
  ru: {
    nav_title: "Диагностика сбоя",
    tab_title: "Диагностика",
    heading_sub: "Разбор ошибок запуска и готовые исправления.",
    empty_title: "Сбоев пока не было",
    empty_desc: "Если игра остановится с ошибкой, окно покажет причину и поможет всё починить.",
    btn_scan_selected: "Проверить выбранный профиль",
    btn_scan_this: "Проверить заново",
    btn_open_modal: "Открыть диагностику",
    btn_launch_again: "Запустить снова",
    btn_copy_summary: "Скопировать отчёт",
    btn_open_crash_file: "Открыть краш-репорт",
    btn_open_crash: "Папка crash-reports",
    btn_open_mods: "Папка mods",
    btn_open_settings: "Настройки профиля",
    btn_open_logs: "Логи",
    btn_open_config: "Папка config",
    btn_close: "Закрыть",
    btn_cancel: "Отмена",
    badge_exit: "Код выхода: {0}",
    status_mod_loading_open: "Игра остановилась на экране ошибки модов",
    status_mod_loading_error: "Ошибка загрузки модов",
    badge_no_errors: "Явных ошибок не найдено",
    card_causes: "Что пошло не так",
    card_applied: "Что уже сделано",
    card_summary: "Сводка",
    card_evidence: "Ключевые строки ошибки",
    no_causes_desc: "Знакомые ошибки в последних логах не встретились. Загляните в детали лога или откройте полный отчёт.",
    kv_profile: "Профиль",
    kv_version: "Версия",
    kv_mods: "Моды",
    kv_mods_summary: "{0}/{2} ОК · {1} с ошибкой",
    kv_issue: "Выход",
    kv_target_detected: "Версия по модам",
    label_java_picker: "Установленные Java",
    fix_apply_java: "Использовать выбранную Java",
    fix_download_java: "Скачать Java {0}",
    fix_ram: "Выделить {0} МБ RAM",
    fix_ram_high: "Задать {0} МБ RAM",
    fix_reset_java: "Включить рекомендованную Java",
    fix_disable_mod: "Отключить {0}",
    fix_enable_mod: "Включить {0}",
    fix_reinstall_mod: "Подобрать версию для {0} {1}",
    fix_install_dep: "Установить {0}",
    fix_installed_done: "Установлено",
    fix_switch_profile: "Переключить сборку на {0} {1}",
    fix_bulk_update: "Обновить моды под {0} {1}",
    fix_bulk_confirm: "Обновить {0} мод(ов) и отключить {1}",
    fix_remove_jvm_flag: "Убрать {0}",
    fix_clear_jvm_args: "Сбросить JVM-аргументы",
    fix_backup_config: "Сбросить конфиг {0}",
    err_no_compatible_title: "Не удалось найти подходящую версию «{0}»",
    err_no_compatible_body: "На Modrinth и CurseForge нет совместимого файла под {1} {2}. Отключите зависимый мод кнопкой выше или добавьте нужный архив вручную в папку mods.",
    err_action_failed_title: "Не получилось применить исправление",
    preview_title: "План обновления под {0} {1}",
    preview_summary: "Для {0} мод(ов) нашлись совместимые версии; {1} без обновления будут отключены.",
    preview_none: "Все совместимые обновления уже установлены.",
    step_identifying: "Проверяем файл {0}...",
    step_searching: "Ищем {0} на Modrinth и CurseForge...",
    step_installing: "Устанавливаем {0}...",
    step_checking_item: "Проверяем {0} ({1} из {2})...",
    step_updating_item: "Обновляем {0} ({1} из {2})...",
    step_disabling_item: "Отключаем {0} ({1} из {2})...",
    step_downloading_java: "Скачиваем Java {0}...",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "{0}: ошибок запуска не найдено.",
    toast_fix_ram: "Память для {1} увеличена до {0} МБ.",
    toast_fix_java: "Для {0} снова выбрана рекомендуемая Java.",
    toast_applied_java: "Для {0} выбрана Java: {1}.",
    toast_downloaded_java: "Скачана Java {0} ({1}). Чтобы использовать её, нажмите «Применить выбранную Java».",
    toast_fix_jvm: "Аргументы JVM профиля {0} обновлены.",
    toast_fix_mod_off: "Мод {0} отключён.",
    toast_fix_mod_on: "Мод {0} снова включён.",
    toast_reinstalled_mod: "Мод {0} обновлён (прежний файл сохранён в резерв).",
    toast_no_compatible_mod: "Файл {0} для {1} {2} не найден на Modrinth и CurseForge.",
    toast_installed_dep: "Библиотека {0} установлена.",
    toast_switched_profile: "Профиль {0} переключён на {1} {2}.",
    toast_bulk_done: "Обновлено модов: {0}, отключено: {1}.",
    toast_fix_config: "Сломанный конфиг перенесён в {0}.",
    toast_fix_failed: "Не получилось: {0}",
    toast_copied: "Отчёт скопирован.",
    toast_no_crash_file: "Файл краш-репорта не найден.",
    no_profile: "Сначала выберите сборку.",
    applied_note: "Готово",

    r_modpack_mismatch_t: "Сборка рассчитана на {3}: {1} из {2} модов несовместимы с {0}",
    r_modpack_mismatch_d: "В профиле выбрано {0}, но большинство включённых модов рассчитано на {3}. Измените настройки профиля или обновите моды.",
    r_mod_loader_t: "«{0}» сделан для {1}, а профиль на {2}",
    r_mod_loader_d: "Мод «{0}» создан для {1} и не запускается на {2}. Установите версию для {2} или отключите мод.",
    r_mod_version_t: "«{0}» рассчитан на Minecraft {1}, а не {2}",
    r_mod_version_d: "Версия мода «{0}» не подходит для Minecraft {2}. Скачайте подходящую сборку или отключите мод.",
    r_java_old_t: "Нужна более новая Java (версия {0})",
    r_java_old_d: "Игра или один из модов требуют Java {0} (class {1}). Переключите версию Java в списке ниже.",
    r_java_high_t: "Нужна Java 8 для старого Forge",
    r_java_high_d: "Эта версия Forge и старые моды работают только на Java 8.",
    r_java_openj9_t: "Выбрана неподходящая JVM OpenJ9",
    r_java_openj9_d: "OpenJ9 ломает загрузчик модов. Переключите профиль на стандартную HotSpot / Adoptium Java.",
    r_java_32bit_t: "Не удалось зарезервировать память Java",
    r_java_32bit_d: "Используется 32-битная Java или выставлен слишком высокий лимит -Xmx.",
    r_jvm_flag_t: "Java не понимает флаг {0}",
    r_jvm_flag_d: "Параметр запуска «{0}» мешает старту игры и был отклонён.",
    r_oom_heap_t: "Не хватило оперативной памяти",
    r_oom_heap_d: "Выделенные {0} МБ RAM закончились (всего в ПК: {1} МБ). Увеличьте лимит памяти.",
    r_oom_direct_t: "Закончилась видеопамять / Direct-буферы",
    r_oom_native_t: "Не хватает системной памяти",
    r_oom_native_d: "Закройте лишние программы и проверьте файл подкачки. Увеличение памяти Java может усугубить сбой.",
    r_disk_full_t: "На диске нет места",
    r_disk_full_d: "Освободите место на дисках с игрой и временными файлами, затем запустите игру снова.",
    r_broken_archive_t: "Повреждён ZIP или JAR",
    r_broken_archive_d: "Найдите имя архива в журнале. Сохраните резервную копию и скачайте файл заново.",
    r_native_library_t: "Не загрузилась системная библиотека",
    r_native_library_d: "Проверьте имя библиотеки в журнале, разрядность Java и карантин антивируса.",
    r_mod_conflict_t: "«{0}» несовместим с «{1}»",
    r_mod_conflict_d: "Эти два мода конфликтуют между собой — один нужно отключить.",
    r_mod_missing_t: "Для «{0}» нужна библиотека {1}",
    r_mod_missing_d: "Без мода «{1}» «{0}» не сможет загрузиться. Установите его сейчас или временно отключите «{0}».",
    r_loader_ver_t: "Устаревшая версия {0} (требуется {1}, установлена {2})",
    r_loader_ver_d: "Моды ({0}) требуют более новую версию {1}. Обновите загрузчик в настройках профиля или отключите эти моды.",
    r_mod_fabric_sub_t: "«{0}» несовместим с установленным Fabric API",
    r_mod_fabric_sub_d: "Моду «{0}» требуется модуль Fabric API «{1}», которого нет в текущей сборке Fabric API для Minecraft {2}. Обновите или отключите «{0}».",
    r_mod_dup_t: "Установлено две копии мода {0}",
    r_mod_dup_d: "В папке mods лежат два файла с одним идентификатором. Оставьте только одну версию.",
    r_mod_config_t: "Повреждён файл настроек {0}",
    r_mod_config_d: "Игре не удалось прочитать «{0}». Сбросьте файл настроек (старая копия сохранится).",
    r_mod_mixin_t: "Ошибка внутри мода «{0}»",
    r_mod_mixin_d: "Произошёл сбой при загрузке кода или инъекции Mixin.",
    r_optifine_t: "OptiFine конфликтует со сборкой",
    r_optifine_d: "OptiFine не работает вместе с текущим загрузчиком или модами Sodium / Iris.",
    r_gl_driver_t: "Ошибка OpenGL или видеодрайвера",
    r_gl_driver_d: "Не удалось создать окно OpenGL или сработал конфликт оверлея (RivaTuner, драйвер GPU).",
    r_unknown_t: "Неизвестный сбой при запуске (код {0})",
    r_unknown_d: "Конкретная причина автоматически не определилась. Проверьте детали лога ниже или откройте полный отчёт.",
    mode_ai: "AI",
    mode_offline: "Офлайн (Very alpha)",
    ai_card_title: "AI-диагностика",
    ai_loading: "Анализирую отчёт о сбое и список модов...",
    ai_confidence_high: "Высокая точность",
    ai_confidence_medium: "Средняя точность",
    ai_confidence_low: "Низкая точность",
    ai_no_actions: "Автоматические исправления не предложены. Проверьте офлайн-правила или детали лога.",
    ai_consent_title: "Включить AI-диагностику сбоев?",
    ai_consent_desc: "Отправляет очищенный хвост лога (до 8 КБ), список модов и версии игры на cf-curseforge-proxy.elijahsydorenko.workers.dev. Пути, токены, почты и IP вырезаются заранее.",
    ai_consent_enable: "Включить AI",
    ai_consent_decline: "Остаться офлайн",
    fix_update_loader: "Обновить {0} до актуальной",
    fix_use_java: "Выбрать Java {0}",
    toast_updated_loader: "Загрузчик {0} обновлён на актуальный ({1}).",
    fix_update_mod: "Обновить {0}",
    card_fixes_title: "Решения",
    btn_apply_all: "Применить все ({0})",
    btn_fix_all: "Исправить всё",
    btn_copy_short: "Копировать",
    step_apply_all: "Применяем исправления ({0} из {1})...",
    toast_apply_all_done: "Применено исправлений: {0}.",
    fix_done_badge: "Готово"
  },
  uk: {
    nav_title: "Діагностика збою",
    tab_title: "Діагностика",
    heading_sub: "Розбір причин крашів і автовиправлення в один клік.",
    empty_title: "Крашів ще не зафіксовано",
    empty_desc: "Після аварійного завершення гри плагін перевірить краш-репорт, журнали, Java і сумісність модів.",
    btn_scan_selected: "Перевірити вибраний профіль",
    btn_scan_this: "Перевірити логи ще раз",
    btn_open_modal: "Відкрити вікно діагностики",
    btn_launch_again: "Перезапустити збірку",
    btn_copy_summary: "Копіювати зведення",
    btn_open_crash_file: "Відкрити краш-репорт",
    btn_open_crash: "Відкрити crash-reports",
    btn_open_mods: "Відкрити моди",
    btn_open_settings: "Налаштування профілю",
    btn_open_logs: "Відкрити логи",
    btn_open_config: "Відкрити config",
    btn_close: "Закрити",
    btn_cancel: "Скасувати",
    badge_exit: "Код виходу: {0}",
    status_mod_loading_open: "Гра зупинилася на екрані помилки модів",
    status_mod_loading_error: "Помилка завантаження модів",
    badge_no_errors: "Явних помилок не знайдено",
    card_causes: "Що пішло не так",
    card_applied: "Що вже змінено",
    card_summary: "Зведення",
    card_evidence: "Ключові рядки помилки",
    no_causes_desc: "Знайомих помилок в останніх журналах не виявлено.",
    kv_profile: "Профіль",
    kv_version: "Версія",
    kv_mods: "Моди",
    kv_mods_summary: "{0}/{2} ОК · {1} з помилкою",
    kv_issue: "Вихід",
    kv_target_detected: "Виявлена версія збірки",
    label_java_picker: "Знайдені версії Java",
    fix_apply_java: "Застосувати вибрану Java",
    fix_download_java: "Завантажити Java {0} (Adoptium)",
    fix_ram: "Збільшити RAM до {0} МБ",
    fix_ram_high: "Встановити RAM {0} МБ",
    fix_reset_java: "Перемкнути на рекомендовану Java",
    fix_disable_mod: "Вимкнути {0}",
    fix_enable_mod: "Увімкнути знову {0}",
    fix_reinstall_mod: "Знайти й перевстановити для {0} {1}",
    fix_install_dep: "Встановити {0}",
    fix_installed_done: "Встановлено",
    fix_switch_profile: "Перемкнути профіль на {0} {1}",
    fix_bulk_update: "Масово оновити моди для {0} {1}",
    fix_bulk_confirm: "Оновити {0} мод(ів) і вимкнути {1}",
    fix_remove_jvm_flag: "Видалити прапорець {0}",
    fix_clear_jvm_args: "Очистити JVM-аргументи профілю",
    fix_backup_config: "Скинути конфіг {0}",
    err_no_compatible_title: "Не вдалося знайти сумісну версію «{0}»",
    err_no_compatible_body: "На Modrinth і CurseForge немає файлу для {1} {2}. Вимкніть залежний мод кнопкою вище або додайте архів вручну в теку mods.",
    err_action_failed_title: "Не вдалося застосувати виправлення",
    preview_title: "План оновлення для {0} {1}",
    preview_summary: "Для {0} мод(ів) знайдено сумісні версії; {1} без оновлення буде безпечно вимкнено.",
    preview_none: "Оновлювати чи вимикати більше нічого.",
    step_identifying: "Визначаємо {0}...",
    step_searching: "Шукаємо сумісну версію для {0}...",
    step_installing: "Встановлюємо {0}...",
    step_checking_item: "Перевіряємо {0} ({1}/{2})...",
    step_updating_item: "Оновлюємо {0} ({1}/{2})...",
    step_disabling_item: "Вимикаємо {0} ({1}/{2})...",
    step_downloading_java: "Завантажуємо Java {0} (Adoptium)...",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "Перевірено ({0}): помилок запуску не знайдено.",
    toast_fix_ram: "Ліміт RAM для {1} оновлено до {0} МБ.",
    toast_fix_java: "Для {0} вибрано рекомендовану Java.",
    toast_applied_java: "Вибрану Java застосовано для {0} ({1}).",
    toast_downloaded_java: "Java {0} завантажено ({1}). Натисніть «Застосувати вибрану Java».",
    toast_fix_jvm: "JVM-аргументи профілю {0} оновлено.",
    toast_fix_mod_off: "Мод {0} вимкнено.",
    toast_fix_mod_on: "Мод {0} знову увімкнено.",
    toast_reinstalled_mod: "Встановлено {0} (старий файл збережено у резерв).",
    toast_no_compatible_mod: "Сумісну версію для {0} ({1} {2}) не знайдено.",
    toast_installed_dep: "Встановлено обов'язкову залежність {0}.",
    toast_switched_profile: "Профіль {0} перемкнено на {1} {2}.",
    toast_bulk_done: "Оновлено модів: {0}, вимкнено несумісних: {1}.",
    toast_fix_config: "Пошкоджений конфіг переміщено до {0}.",
    toast_fix_failed: "Не вдалося застосувати виправлення: {0}",
    toast_copied: "Діагностичне зведення скопійовано.",
    toast_no_crash_file: "Краш-репорт або журнал у профілі не знайдено.",
    no_profile: "Спочатку виберіть профіль.",
    applied_note: "Готово",

    r_modpack_mismatch_t: "Профіль налаштовано на {0}, але {1} з {2} модів зібрані під {3}",
    r_modpack_mismatch_d: "У профілі вибрано {0}, але більшість увімкнених модів розраховано на {3}. Змініть налаштування профілю або оновіть моди.",
    r_mod_loader_t: "Інший завантажувач у {0} (для {1}, у профілі {2})",
    r_mod_loader_d: "Мод «{0}» створено для {1}, він не працює на {2}.",
    r_mod_version_t: "Несумісна версія Minecraft у {0} (потрібна {1}, у профілі {2})",
    r_mod_version_d: "Мод «{0}» не підтримує Minecraft {2}. Перевстановіть сумісну версію або вимкніть його.",
    r_java_old_t: "Застаріла версія Java (потрібна Java {0})",
    r_java_old_d: "Гра або мод скомпільовані для Java {0} (версія класу {1}).",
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
    r_oom_native_t: "Бракує системної пам’яті",
    r_oom_native_d: "Закрийте зайві програми та перевірте файл підкачки. Збільшення пам’яті Java може погіршити ситуацію.",
    r_disk_full_t: "Диск заповнений",
    r_disk_full_d: "Звільніть місце на дисках з грою й тимчасовими файлами та запустіть гру знову.",
    r_broken_archive_t: "Пошкоджено ZIP або JAR",
    r_broken_archive_d: "Знайдіть назву архіву в журналі. Збережіть резервну копію та завантажте файл знову.",
    r_native_library_t: "Не завантажено системну бібліотеку",
    r_native_library_d: "Перевірте назву бібліотеки в журналі, розрядність Java та карантин антивірусу.",
    r_mod_conflict_t: "Конфлікт модів ({0} і {1})",
    r_mod_conflict_d: "Встановлені моди несумісні один з одним.",
    r_mod_missing_t: "Для «{0}» потрібна бібліотека {1}",
    r_mod_missing_d: "Без «{1}» мод «{0}» не запуститься. Встановіть її зараз або тимчасово вимкніть «{0}».",
    r_loader_ver_t: "Застаріла версія {0} (потрібна {1}, встановлена {2})",
    r_loader_ver_d: "Моди ({0}) потребують новішу версію {1}. Оновіть завантажувач у налаштуваннях профілю або вимкніть ці моди.",
    r_mod_fabric_sub_t: "«{0}» несумісний зі встановленим Fabric API",
    r_mod_fabric_sub_d: "Моду «{0}» потрібен модуль Fabric API «{1}», якого немає в поточній збірці Fabric API для Minecraft {2}. Оновіть або вимкніть «{0}».",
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
    r_unknown_d: "Гра завершилася з невідомою помилкою. Перевірте рядки журналу нижче.",
    mode_ai: "AI",
    mode_offline: "Офлайн (Very alpha)",
    ai_card_title: "AI-діагностика",
    ai_loading: "Аналізую звіт про збій та список модів...",
    ai_confidence_high: "Висока точність",
    ai_confidence_medium: "Середня точність",
    ai_confidence_low: "Низька точність",
    ai_no_actions: "Автоматичні виправлення не запропоновані. Перевірте офлайн-правила або журнал.",
    ai_consent_title: "Увімкнути AI-діагностику збоїв?",
    ai_consent_desc: "Надсилає очищений фрагмент логу (до 8 КБ), список модів і версії гри на cf-curseforge-proxy.elijahsydorenko.workers.dev. Шляхи, токени, пошти та IP видаляються заздалегідь.",
    ai_consent_enable: "Увімкнути AI",
    ai_consent_decline: "Залишитися офлайн",
    fix_update_loader: "Оновити {0} до актуальної",
    fix_use_java: "Вибрати Java {0}",
    toast_updated_loader: "Завантажувач {0} оновлено на актуальний ({1}).",
    fix_update_mod: "Оновити {0}",
    card_fixes_title: "Рішення",
    btn_apply_all: "Застосувати всі ({0})",
    btn_fix_all: "Виправити все",
    btn_copy_short: "Копіювати",
    step_apply_all: "Застосування виправлень ({0} з {1})...",
    toast_apply_all_done: "Застосовано виправлень: {0}.",
    fix_done_badge: "Готово"
  },
  de: {
    nav_title: "Crash-Doktor",
    tab_title: "Diagnose",
    heading_sub: "Präzise Absturzanalyse mit interaktiven Reparaturen.",
    empty_title: "Noch keine Abstürze erkannt",
    empty_desc: "Nach einem Absturz prüft Crash-Doktor Berichte, Logs, Java und alle installierten Mods.",
    btn_scan_selected: "Ausgewähltes Profil prüfen",
    btn_scan_this: "Logs erneut prüfen",
    btn_open_modal: "Diagnosefenster öffnen",
    btn_launch_again: "Profil neu starten",
    btn_copy_summary: "Bericht kopieren",
    btn_open_crash_file: "Crash-Report öffnen",
    btn_open_crash: "crash-reports öffnen",
    btn_open_mods: "Mods öffnen",
    btn_open_settings: "Profileinstellungen",
    btn_open_logs: "Logs öffnen",
    btn_open_config: "Config-Ordner öffnen",
    btn_close: "Schließen",
    btn_cancel: "Abbrechen",
    badge_exit: "Exit-Code: {0}",
    status_mod_loading_open: "Mod-Ladefehler im laufenden Spiel",
    status_mod_loading_error: "Mod-Ladefehler",
    badge_no_errors: "Kein kritisches Muster gefunden",
    card_causes: "Erkannte Ursachen & Lösungen",
    card_applied: "Angewendete Änderungen",
    card_summary: "Zusammenfassung",
    card_evidence: "Erkannte Fehlerzeilen",
    no_causes_desc: "In den aktuellen Logs wurde keine bekannte Absturzsignatur gefunden.",
    kv_profile: "Profil",
    kv_version: "Version",
    kv_mods: "Mods",
    kv_mods_summary: "{0}/{2} OK · {1} Fehler",
    kv_issue: "Status",
    kv_target_detected: "Erkanntes Modpack-Ziel",
    label_java_picker: "Gefundene Java-Installationen",
    fix_apply_java: "Gewähltes Java anwenden",
    fix_download_java: "Java {0} herunterladen (Adoptium)",
    fix_ram: "RAM auf {0} MB erhöhen",
    fix_ram_high: "RAM auf {0} MB setzen",
    fix_reset_java: "Empfohlenes Java verwenden",
    fix_disable_mod: "{0} deaktivieren",
    fix_enable_mod: "{0} wieder aktivieren",
    fix_reinstall_mod: "Passend für {0} {1} installieren",
    fix_install_dep: "{0} installieren",
    fix_installed_done: "Installiert",
    fix_switch_profile: "Profil auf {0} {1} umstellen",
    fix_bulk_update: "Mods auf {0} {1} aktualisieren",
    fix_bulk_confirm: "{0} Mod(s) aktualisieren & {1} deaktivieren",
    fix_remove_jvm_flag: "Flag {0} entfernen",
    fix_clear_jvm_args: "Profil-JVM-Argumente leeren",
    fix_backup_config: "Defekte Config zurücksetzen ({0})",
    err_no_compatible_title: "Keine passende Version für {0} gefunden",
    err_no_compatible_body: "Weder Modrinth noch CurseForge bietet eine Datei für {1} {2}. Deaktiviere die abhängige Mod oder lege die Datei manuell in den mods-Ordner.",
    err_action_failed_title: "Reparatur fehlgeschlagen",
    preview_title: "Update-Vorschau für {0} {1}",
    preview_summary: "{0} Mod(s) haben passende Versionen; {1} ohne Update werden sicher deaktiviert.",
    preview_none: "Keine passenden Updates verfügbar.",
    step_identifying: "Identifiziere {0}...",
    step_searching: "Suche kompatible Version für {0}...",
    step_installing: "Installiere {0}...",
    step_checking_item: "Prüfe {0} ({1}/{2})...",
    step_updating_item: "Aktualisiere {0} ({1}/{2})...",
    step_disabling_item: "Deaktiviere {0} ({1}/{2})...",
    step_downloading_java: "Lade Java {0} (Adoptium) herunter...",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "{0} geprüft: keine Startfehler gefunden.",
    toast_fix_ram: "RAM für {1} auf {0} MB aktualisiert.",
    toast_fix_java: "{0} nutzt nun das empfohlene Java.",
    toast_applied_java: "Java für {0} geändert ({1}).",
    toast_downloaded_java: "Java {0} heruntergeladen ({1}). Klicke zum Anwenden auf «Gewähltes Java anwenden».",
    toast_fix_jvm: "JVM-Argumente für {0} aktualisiert.",
    toast_fix_mod_off: "Mod {0} deaktiviert.",
    toast_fix_mod_on: "Mod {0} wieder aktiviert.",
    toast_reinstalled_mod: "{0} installiert (alte Datei gesichert).",
    toast_no_compatible_mod: "Keine kompatible Version für {0} ({1} {2}) gefunden.",
    toast_installed_dep: "Abhängigkeit {0} installiert.",
    toast_switched_profile: "Profil {0} auf {1} {2} umgestellt.",
    toast_bulk_done: "{0} Mod(s) aktualisiert und {1} deaktiviert.",
    toast_fix_config: "Defekte Config nach {0} verschoben.",
    toast_fix_failed: "Reparatur fehlgeschlagen: {0}",
    toast_copied: "Diagnosebericht kopiert.",
    toast_no_crash_file: "Kein Crash-Report oder Log in diesem Profil gefunden.",
    no_profile: "Bitte zuerst ein Profil wählen.",
    applied_note: "Angewendet",

    r_modpack_mismatch_t: "Profil steht auf {0}, aber {1} von {2} Mods sind für {3}",
    r_modpack_mismatch_d: "Das Profil verwendet {0}, die meisten aktiven Mods sind jedoch für {3} vorgesehen. Passe das Profil an oder aktualisiere die Mods.",
    r_mod_loader_t: "Falscher Loader bei {0} (für {1}, Profil nutzt {2})",
    r_mod_loader_d: "Mod '{0}' ist für {1} gebaut und startet nicht unter {2}.",
    r_mod_version_t: "Falsche Minecraft-Version bei {0} (braucht {1}, Profil hat {2})",
    r_mod_version_d: "Mod '{0}' unterstützt Minecraft {2} nicht.",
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
    r_oom_native_t: "Nativer Speicher erschöpft",
    r_oom_native_d: "Andere Programme schließen und Auslagerungsdatei prüfen. Mehr Java-Heap kann das Problem verschärfen.",
    r_disk_full_t: "Datenträger voll",
    r_disk_full_d: "Platz für Spiel und temporäre Dateien schaffen und neu starten.",
    r_broken_archive_t: "Beschädigte ZIP- oder JAR-Datei",
    r_broken_archive_d: "Dateinamen im Protokoll prüfen, Sicherung anlegen und Datei erneut herunterladen.",
    r_native_library_t: "Native Bibliothek nicht geladen",
    r_native_library_d: "Bibliotheksnamen im Protokoll, Java-Architektur und Quarantäne des Virenscanners prüfen.",
    r_mod_conflict_t: "Mod-Konflikt erkannt ({0} vs. {1})",
    r_mod_conflict_d: "Zwei installierte Mods sind miteinander inkompatibel.",
    r_mod_missing_t: "'{0}' benötigt {1}",
    r_mod_missing_d: "'{0}' kann ohne '{1}' nicht starten. Jetzt automatisch installieren oder Mod vorübergehend deaktivieren.",
    r_loader_ver_t: "{0}-Version zu alt (benötigt {1}, installiert {2})",
    r_loader_ver_d: "Die Mods ({0}) benötigen eine neuere {1}-Version. Aktualisiere den Loader in den Profileinstellungen oder deaktiviere diese Mods.",
    r_mod_fabric_sub_t: "'{0}' ist mit dem installierten Fabric API inkompatibel",
    r_mod_fabric_sub_d: "'{0}' benötigt das Fabric-API-Modul '{1}', das im aktuellen Fabric API für Minecraft {2} fehlt. Aktualisiere oder deaktiviere '{0}'.",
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
    r_unknown_d: "Das Spiel wurde ohne bekanntes Absturzmuster beendet.",
    mode_ai: "AI",
    mode_offline: "Offline (Very alpha)",
    ai_card_title: "KI-Diagnose",
    ai_loading: "Absturzbericht und Modliste werden analysiert...",
    ai_confidence_high: "Hohe Sicherheit",
    ai_confidence_medium: "Mittlere Sicherheit",
    ai_confidence_low: "Geringe Sicherheit",
    ai_no_actions: "Keine automatischen Korrekturen vorgeschlagen. Offline-Regeln oder Log-Details prüfen.",
    ai_consent_title: "Optionale KI-Absturzanalyse aktivieren?",
    ai_consent_desc: "Sendet einen bereinigten Log-Ausschnitt (max. 8 KB), Modliste und Versionsdaten an cf-curseforge-proxy.elijahsydorenko.workers.dev. Pfade, Tokens, E-Mails und IPs werden vorher entfernt.",
    ai_consent_enable: "KI aktivieren",
    ai_consent_decline: "Offline bleiben",
    fix_update_loader: "{0} auf neueste aktualisieren",
    fix_use_java: "Java {0} verwenden",
    toast_updated_loader: "Loader für {0} auf {1} aktualisiert.",
    fix_update_mod: "{0} aktualisieren",
    card_fixes_title: "Empfohlene Korrekturen",
    btn_apply_all: "Alle beheben ({0})",
    btn_fix_all: "Alle beheben",
    btn_copy_short: "Kopieren",
    step_apply_all: "Behebungen werden angewendet ({0}/{1})...",
    toast_apply_all_done: "{0} Behebung(en) angewendet.",
    fix_done_badge: "Erledigt"
  },
  fr: {
    nav_title: "Docteur Crash",
    tab_title: "Diagnostics",
    heading_sub: "Analyse des plantages et correctifs guidés.",
    empty_title: "Aucun plantage détecté",
    empty_desc: "Lors d'un plantage, les rapports, journaux, Java et la compatibilité des mods sont analysés ici.",
    btn_scan_selected: "Analyser le profil sélectionné",
    btn_scan_this: "Analyser à nouveau",
    btn_open_modal: "Ouvrir la fenêtre de diagnostic",
    btn_launch_again: "Relancer le profil",
    btn_copy_summary: "Copier le résumé",
    btn_open_crash_file: "Ouvrir le rapport de crash",
    btn_open_crash: "Ouvrir crash-reports",
    btn_open_mods: "Ouvrir Mods",
    btn_open_settings: "Paramètres du profil",
    btn_open_logs: "Ouvrir Logs",
    btn_open_config: "Ouvrir dossier config",
    btn_close: "Fermer",
    btn_cancel: "Annuler",
    badge_exit: "Code de sortie : {0}",
    status_mod_loading_open: "Erreur de chargement des mods dans le jeu ouvert",
    status_mod_loading_error: "Erreur de chargement des mods",
    badge_no_errors: "Aucune signature critique trouvée",
    card_causes: "Causes et solutions proposées",
    card_applied: "Actions appliquées",
    card_summary: "Résumé",
    card_evidence: "Lignes d'erreur clés",
    no_causes_desc: "Aucun motif d'erreur connu n'a été détecté dans les journaux récents.",
    kv_profile: "Profil",
    kv_version: "Version",
    kv_mods: "Mods",
    kv_mods_summary: "{0}/{2} OK · {1} erreur(s)",
    kv_issue: "Sortie",
    kv_target_detected: "Cible détectée du modpack",
    label_java_picker: "Versions Java détectées",
    fix_apply_java: "Appliquer le Java sélectionné",
    fix_download_java: "Télécharger Java {0} (Adoptium)",
    fix_ram: "Augmenter la RAM à {0} Mo",
    fix_ram_high: "Définir la RAM à {0} Mo",
    fix_reset_java: "Utiliser Java recommandé",
    fix_disable_mod: "Désactiver {0}",
    fix_enable_mod: "Réactiver {0}",
    fix_reinstall_mod: "Réinstaller pour {0} {1}",
    fix_install_dep: "Installer {0}",
    fix_installed_done: "Installé",
    fix_switch_profile: "Basculer le profil vers {0} {1}",
    fix_bulk_update: "Mettre à jour les mods pour {0} {1}",
    fix_bulk_confirm: "Mettre à jour {0} mod(s) & désactiver {1}",
    fix_remove_jvm_flag: "Supprimer {0}",
    fix_clear_jvm_args: "Effacer les arguments JVM",
    fix_backup_config: "Réinitialiser la config ({0})",
    err_no_compatible_title: "Version compatible introuvable pour {0}",
    err_no_compatible_body: "Aucune archive compatible sur Modrinth ou CurseForge pour {1} {2}. Désactivez le mod dépendant ci-dessus ou ajoutez le fichier manuellement.",
    err_action_failed_title: "Le correctif a échoué",
    preview_title: "Plan de mise à jour pour {0} {1}",
    preview_summary: "{0} mod(s) ont une version compatible ; {1} sans version compatible seront désactivés.",
    preview_none: "Aucune mise à jour restante.",
    step_identifying: "Identification de {0}...",
    step_searching: "Recherche d'une version compatible pour {0}...",
    step_installing: "Installation de {0}...",
    step_checking_item: "Vérification de {0} ({1}/{2})...",
    step_updating_item: "Mise à jour de {0} ({1}/{2})...",
    step_disabling_item: "Désactivation de {0} ({1}/{2})...",
    step_downloading_java: "Téléchargement de Java {0} (Adoptium)...",
    toast_crash_found: "{0} : {1}",
    toast_scanned_clean: "{0} vérifié : aucune erreur détectée.",
    toast_fix_ram: "RAM de {1} mise à jour à {0} Mo.",
    toast_fix_java: "{0} utilise désormais Java recommandé.",
    toast_applied_java: "Java personnalisé appliqué à {0} ({1}).",
    toast_downloaded_java: "Java {0} téléchargé ({1}). Cliquez sur Appliquer pour l'utiliser.",
    toast_fix_jvm: "Arguments JVM mis à jour pour {0}.",
    toast_fix_mod_off: "Mod {0} désactivé.",
    toast_fix_mod_on: "Mod {0} réactivé.",
    toast_reinstalled_mod: "{0} installé (ancien fichier sauvegardé).",
    toast_no_compatible_mod: "Aucune version compatible trouvée pour {0} ({1} {2}).",
    toast_installed_dep: "Dépendance requise {0} installée.",
    toast_switched_profile: "Profil {0} basculé vers {1} {2}.",
    toast_bulk_done: "{0} mod(s) mis à jour et {1} désactivés.",
    toast_fix_config: "Configuration déplacée vers {0}.",
    toast_fix_failed: "Échec du correctif : {0}",
    toast_copied: "Résumé copié dans le presse-papiers.",
    toast_no_crash_file: "Aucun rapport ou journal trouvé dans ce profil.",
    no_profile: "Sélectionnez d'abord un profil.",
    applied_note: "Appliqué",

    r_modpack_mismatch_t: "Le profil cible {0}, mais {1} sur {2} mods sont pour {3}",
    r_modpack_mismatch_d: "Le profil utilise {0}, mais la plupart des mods activés sont prévus pour {3}. Modifiez le profil ou mettez à jour les mods.",
    r_mod_loader_t: "Mauvais chargeur pour {0} (pour {1}, profil {2})",
    r_mod_loader_d: "Le mod '{0}' est conçu pour {1} et ne fonctionne pas sous {2}.",
    r_mod_version_t: "Version Minecraft incompatible pour {0} (requiert {1}, profil {2})",
    r_mod_version_d: "Le mod '{0}' ne prend pas en charge Minecraft {2}.",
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
    r_oom_native_t: "Mémoire native épuisée",
    r_oom_native_d: "Fermez les autres applications et vérifiez le fichier d’échange. Augmenter le tas Java peut aggraver le problème.",
    r_disk_full_t: "Disque plein",
    r_disk_full_d: "Libérez de la place pour le jeu et les fichiers temporaires, puis relancez le jeu.",
    r_broken_archive_t: "ZIP ou JAR endommagé",
    r_broken_archive_d: "Repérez le fichier dans le journal, sauvegardez-le et téléchargez-le à nouveau.",
    r_native_library_t: "Échec du chargement d’une bibliothèque native",
    r_native_library_d: "Vérifiez son nom dans le journal, l’architecture Java et la quarantaine de l’antivirus.",
    r_mod_conflict_t: "Conflit de mods ({0} vs {1})",
    r_mod_conflict_d: "Des mods installés sont incompatibles entre eux.",
    r_mod_missing_t: "'{0}' requiert {1}",
    r_mod_missing_d: "'{0}' ne peut pas démarrer sans '{1}'. Installez-le maintenant ou désactivez temporairement ce mod.",
    r_loader_ver_t: "Version de {0} trop ancienne (requiert {1}, installée {2})",
    r_loader_ver_d: "Les mods ({0}) nécessitent une version plus récente de {1}. Mettez à jour le chargeur dans les paramètres du profil ou désactivez ces mods.",
    r_mod_fabric_sub_t: "'{0}' est incompatible avec le Fabric API installé",
    r_mod_fabric_sub_d: "'{0}' requiert le module Fabric API '{1}', absent de la version actuelle de Fabric API pour Minecraft {2}. Mettez à jour ou désactivez '{0}'.",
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
    r_unknown_d: "Le jeu s'est fermé avec une erreur sans signature reconnue.",
    mode_ai: "AI",
    mode_offline: "Hors ligne (Very alpha)",
    ai_card_title: "Diagnostic IA",
    ai_loading: "Analyse du rapport de plantage et des mods...",
    ai_confidence_high: "Confiance élevée",
    ai_confidence_medium: "Confiance moyenne",
    ai_confidence_low: "Faible confiance",
    ai_no_actions: "Aucune correction automatique suggérée. Consultez le mode hors ligne ou le journal.",
    ai_consent_title: "Activer l'analyse IA optionnelle ?",
    ai_consent_desc: "Envoie un extrait nettoyé du journal (max. 8 Ko), la liste des mods et les versions à cf-curseforge-proxy.elijahsydorenko.workers.dev. Chemins, jetons, e-mails et IP sont retirés avant envoi.",
    ai_consent_enable: "Activer l'IA",
    ai_consent_decline: "Rester hors ligne",
    fix_update_loader: "Mettre à jour {0}",
    fix_use_java: "Utiliser Java {0}",
    toast_updated_loader: "Chargeur de {0} mis à jour vers {1}.",
    fix_update_mod: "Mettre à jour {0}",
    card_fixes_title: "Solutions",
    btn_apply_all: "Tout appliquer ({0})",
    btn_fix_all: "Tout corriger",
    btn_copy_short: "Copier",
    step_apply_all: "Application des correctifs ({0}/{1})...",
    toast_apply_all_done: "{0} correctif(s) appliqué(s).",
    fix_done_badge: "Fait"
  },
  tr: {
    nav_title: "Çökme Doktoru",
    tab_title: "Tanılama",
    heading_sub: "Minecraft çökme nedenlerini analiz eder ve yönlendirmeli çözümler sunar.",
    empty_title: "Henüz çökme algılanmadı",
    empty_desc: "Bir profil hatayla kapandığında raporlar, günlükler, Java ve mod uyumluluğu burada incelenir.",
    btn_scan_selected: "Seçili profili tara",
    btn_scan_this: "Günlükleri yeniden tara",
    btn_open_modal: "Tanılama penceresini aç",
    btn_launch_again: "Profili yeniden başlat",
    btn_copy_summary: "Özeti kopyala",
    btn_open_crash_file: "Çökme raporunu aç",
    btn_open_crash: "crash-reports aç",
    btn_open_mods: "Modları aç",
    btn_open_settings: "Profil ayarları",
    btn_open_logs: "Günlükleri aç",
    btn_open_config: "Config klasörünü aç",
    btn_close: "Kapat",
    btn_cancel: "İptal",
    badge_exit: "Çıkış kodu: {0}",
    status_mod_loading_open: "Açık oyunda mod yükleme hatası",
    status_mod_loading_error: "Mod yükleme hatası",
    badge_no_errors: "Bilinen kritik desen bulunamadı",
    card_causes: "Tespit Edilen Nedenler ve Çözümler",
    card_applied: "Uygulanan Değişiklikler",
    card_summary: "Özet",
    card_evidence: "Tespit edilen hata satırları",
    no_causes_desc: "Son günlüklerde bilinen bir çökme deseni bulunamadı.",
    kv_profile: "Profil",
    kv_version: "Sürüm",
    kv_mods: "Modlar",
    kv_mods_summary: "{0}/{2} OK · {1} sorun",
    kv_issue: "Çıkış",
    kv_target_detected: "Algılanan Mod Paketi Hedefi",
    label_java_picker: "Bulunan Java Sürümleri",
    fix_apply_java: "Seçilen Java'yı uygula",
    fix_download_java: "Java {0} indir (Adoptium)",
    fix_ram: "RAM'i {0} MB değerine yükselt",
    fix_ram_high: "RAM'i {0} MB olarak ayarla",
    fix_reset_java: "Önerilen Java'yı kullan",
    fix_disable_mod: "{0} devre dışı bırak",
    fix_enable_mod: "{0} yeniden etkinleştir",
    fix_reinstall_mod: "{0} {1} için yeniden yükle",
    fix_install_dep: "{0} yükle",
    fix_installed_done: "Yüklendi",
    fix_switch_profile: "Profili {0} {1} yap",
    fix_bulk_update: "Modları {0} {1} için güncelle",
    fix_bulk_confirm: "{0} modu güncelle ve {1} devre dışı bırak",
    fix_remove_jvm_flag: "{0} bayrağını kaldır",
    fix_clear_jvm_args: "Profil JVM argümanlarını temizle",
    fix_backup_config: "Bozuk yapılandırmayı sıfırla ({0})",
    err_no_compatible_title: "{0} için uyumlu sürüm bulunamadı",
    err_no_compatible_body: "Modrinth ve CurseForge üzerinde {1} {2} için uyumlu dosya yok. Bağlı modu kapatın veya dosyayı mods klasörüne ekleyin.",
    err_action_failed_title: "Düzeltme uygulanamadı",
    preview_title: "{0} {1} için Güncelleme Planı",
    preview_summary: "{0} mod için uyumlu sürüm bulundu; uyumlu sürümü olmayan {1} mod devre dışı bırakılacak.",
    preview_none: "Uygulanacak güncelleme bulunamadı.",
    step_identifying: "{0} tanımlanıyor...",
    step_searching: "{0} için uyumlu sürüm aranıyor...",
    step_installing: "{0} kuruluyor...",
    step_checking_item: "{0} kontrol ediliyor ({1}/{2})...",
    step_updating_item: "{0} güncelleniyor ({1}/{2})...",
    step_disabling_item: "{0} devre dışı bırakılıyor ({1}/{2})...",
    step_downloading_java: "Java {0} indiriliyor (Adoptium)...",
    toast_crash_found: "{0}: {1}",
    toast_scanned_clean: "{0} kontrol edildi: başlatma hatası bulunamadı.",
    toast_fix_ram: "{1} için RAM {0} MB olarak güncellendi.",
    toast_fix_java: "{0} için önerilen Java seçildi.",
    toast_applied_java: "{0} için özel Java uygulandı ({1}).",
    toast_downloaded_java: "Java {0} indirildi ({1}). Kullanmak için «Seçilen Java'yı uygula»ya tıklayın.",
    toast_fix_jvm: "{0} JVM argümanları güncellendi.",
    toast_fix_mod_off: "{0} modu devre dışı bırakıldı.",
    toast_fix_mod_on: "{0} modu tekrar etkinleştirildi.",
    toast_reinstalled_mod: "{0} kuruldu (eski dosya yedeklendi).",
    toast_no_compatible_mod: "{0} ({1} {2}) için uyumlu sürüm bulunamadı.",
    toast_installed_dep: "Gerekli bağımlılık {0} kuruldu.",
    toast_switched_profile: "{0} profili {1} {2} olarak değiştirildi.",
    toast_bulk_done: "{0} mod güncellendi, {1} mod devre dışı bırakıldı.",
    toast_fix_config: "Bozuk yapılandırma {0} konumuna taşındı.",
    toast_fix_failed: "Düzeltme uygulanamadı: {0}",
    toast_copied: "Tanılama özeti kopyalandı.",
    toast_no_crash_file: "Profil içinde çökme raporu veya günlük bulunamadı.",
    no_profile: "Önce bir profil seçin.",
    applied_note: "Uygulandı",

    r_modpack_mismatch_t: "Profil {0} olarak ayarlı, ancak {2} moddan {1} tanesi {3} için",
    r_modpack_mismatch_d: "Profil {0} kullanıyor ancak etkin modların çoğu {3} için hazırlanmış. Profil ayarlarını değiştirin veya modları güncelleyin.",
    r_mod_loader_t: "{0} farklı yükleyici için (mod {1}, profil {2})",
    r_mod_loader_d: "'{0}' modu {1} içindir ve {2} üzerinde çalışmaz.",
    r_mod_version_t: "{0} Minecraft sürümüyle uyumsuz ({1} gerekli, profil {2})",
    r_mod_version_d: "'{0}' modu Minecraft {2} sürümünü desteklemiyor.",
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
    r_oom_native_t: "Yerel bellek yetersiz",
    r_oom_native_d: "Diğer uygulamaları kapatıp disk belleğini kontrol edin. Java belleğini artırmak sorunu büyütebilir.",
    r_disk_full_t: "Disk dolu",
    r_disk_full_d: "Oyun ve geçici dosyalar için yer açıp oyunu yeniden başlatın.",
    r_broken_archive_t: "ZIP veya JAR bozuk",
    r_broken_archive_d: "Günlükteki dosyayı yedekleyin ve yeniden indirin.",
    r_native_library_t: "Yerel kitaplık yüklenemedi",
    r_native_library_d: "Günlükteki kitaplık adını, Java mimarisini ve antivirüs karantinasını kontrol edin.",
    r_mod_conflict_t: "Çakışan modlar ({0} ve {1})",
    r_mod_conflict_d: "Yüklü modlar birbirleriyle uyumsuzdur.",
    r_mod_missing_t: "'{0}' için {1} gerekli",
    r_mod_missing_d: "'{0}' modu '{1}' olmadan başlayamaz. Şimdi otomatik kurun veya modu geçici olarak kapatın.",
    r_loader_ver_t: "{0} sürümü çok eski ({1} gerekli, yüklü {2})",
    r_loader_ver_d: "Modlar ({0}) daha yeni bir {1} sürümü gerektiriyor. Profil ayarlarından yükleyiciyi güncelleyin veya bu modları kapatın.",
    r_mod_fabric_sub_t: "'{0}' yüklü Fabric API ile uyumsuz",
    r_mod_fabric_sub_d: "'{0}' modu Minecraft {2} için yüklü Fabric API'de bulunmayan '{1}' modülünü gerektiriyor. '{0}' modunu güncelleyin veya kapatın.",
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
    r_unknown_d: "Oyun bilinen bir imza olmadan hatayla kapandı.",
    mode_ai: "AI",
    mode_offline: "Çevrimdışı (Very alpha)",
    ai_card_title: "Yapay Zeka Tanısı",
    ai_loading: "Çökme raporu ve mod listesi inceleniyor...",
    ai_confidence_high: "Yüksek güven",
    ai_confidence_medium: "Orta güven",
    ai_confidence_low: "Düşük güven",
    ai_no_actions: "Otomatik düzeltme önerilmedi. Çevrimdışı kuralları veya günlüğü inceleyin.",
    ai_consent_title: "İsteğe bağlı yapay zeka analizi açılsın mı?",
    ai_consent_desc: "Temizlenmiş günlük sonunu (maks. 8 KB), mod listesini ve sürüm bilgilerini cf-curseforge-proxy.elijahsydorenko.workers.dev adresine gönderir. Yollar, belirteçler, e-postalar ve IP'ler önceden silinir.",
    ai_consent_enable: "AI'yi aç",
    ai_consent_decline: "Çevrimdışı kal",
    fix_update_loader: "{0} yükleyicisini güncelle",
    fix_use_java: "Java {0} kullan",
    toast_updated_loader: "{0} yükleyicisi {1} sürümüne güncellendi.",
    fix_update_mod: "{0} modunu güncelle",
    card_fixes_title: "Önerilen çözümler",
    btn_apply_all: "Tümünü uygula ({0})",
    btn_fix_all: "Tümünü Düzelt",
    btn_copy_short: "Kopyala",
    step_apply_all: "Düzeltmeler uygulanıyor ({0}/{1})...",
    toast_apply_all_done: "{0} düzeltme uygulandı.",
    fix_done_badge: "Tamamlandı"
  }
};

export function register(api) {
  let currentLang = normalizeLang(api.launcher.getLanguage ? api.launcher.getLanguage() : "en");
  let activeModal = null;
  let activeModalInstanceId = null;
  const reportsByInstance = {};
  const activeSessions = {};
  const suppressRelaunchUntil = {};
  const SESSION_RING_CAPACITY = 260;
  let aiRunCounter = 0;

  if (api.ai && typeof api.ai.checkStatus === "function") {
    try {
      Promise.resolve(api.ai.checkStatus(false)).catch(() => false);
    } catch (_) {}
  }

  function mayContainCrashReportSaved(line) {
    return line.indexOf("crash report") >= 0 || line.indexOf("Crash report") >= 0 || line.indexOf("CRASH REPORT") >= 0;
  }

  function mayContainLiveCrashSignal(line) {
    return line.indexOf("Exception") >= 0 ||
      line.indexOf("Error") >= 0 ||
      line.indexOf("error") >= 0 ||
      line.indexOf("crash") >= 0 ||
      line.indexOf("Crash") >= 0 ||
      line.indexOf("failed") >= 0 ||
      line.indexOf("Failed") >= 0 ||
      line.indexOf("Incompatible") >= 0 ||
      line.indexOf("incompatible") >= 0 ||
      line.indexOf("Missing") >= 0 ||
      line.indexOf("not installed") >= 0 ||
      line.indexOf("broken mod") >= 0 ||
      line.indexOf("fatal") >= 0 ||
      line.indexOf("FATAL") >= 0;
  }

  const LIVE_CRASH_LOG_REGEX = /(?:\bnet\.minecraftforge\.fml\.ModLoadingException\b|\bnet\.neoforged\.fml\.ModLoadingException\b|ModLoadingException:|ModResolutionException:|Mod Loading has failed|Missing or unsupported mandatory dependencies:|Incompatible mods found!|Incompatible mod set!|Currently,\s+[A-Za-z0-9_.-]+\s+is not installed|Crash report saved to\b|Saved crash report to\b|MixinApplyError|InvalidMixinException|UnsupportedClassVersionError|\bOutOfMemoryError\b|Cowardly refusing to send event\s+\S+\s+to a broken mod state|Minecraft has crashed!|Mod loading error has occurred|# A fatal error has been detected by the Java Runtime Environment)/i;
  const MOD_LOAD_FAILURE_LOG_REGEX = /(?:Mod Loading has failed|Missing or unsupported mandatory dependencies:|Incompatible mods found!|Incompatible mod set!|Mod loading error has occurred|DuplicateModsFoundException|Found duplicate mods|MixinApplyError|InvalidMixinException)/i;
  const CRASH_REPORT_SAVED_REGEX = /(?:Crash report saved to|Saved crash report to)[:\s]+([^\r\n\]<>"]+?\.txt)(?=[\]\r\n<"]|$)/i;

  function normalizeLang(code) {
    const clean = String(code || "en").trim().toLowerCase().replace(/_/g, "-");
    if (clean === "pt" || clean.startsWith("pt-")) return "pt-BR";
    const base = clean.split("-")[0];
    return Object.prototype.hasOwnProperty.call(I18N, base) ? base : "en";
  }

  function t(key) {
    const args = arguments;
    const dict = I18N[currentLang] || I18N.en;
    let str = dict[key] !== undefined ? dict[key] : (I18N.en[key] !== undefined ? I18N.en[key] : key);
    return str.replace(/\{(\d+)\}/g, (token, index) => {
      const arg = Number(index) + 1;
      return arg < args.length ? String(args[arg] == null ? "" : args[arg]) : token;
    });
  }

  function formatCauseText(key, args) {
    return t.apply(null, [key].concat(args || []));
  }

  function safeReadLimited(path, maxChars) {
    if (!path) return "";
    try {
      if (!api.fs.exists(path)) return "";
      const text = api.fs.readText(path, maxChars) || "";
      if (text.length <= maxChars) return text;
      return text.slice(0, Math.floor(maxChars * 0.35)) + "\n...\n" + text.slice(text.length - Math.floor(maxChars * 0.65));
    } catch (e) {
      api.log.warn("Crash Doctor read skipped (" + path + "): " + e);
      return "";
    }
  }

  function listCrashReportFiles(instancePath) {
    if (!instancePath) return [];
    try {
      const crashDir = api.fs.join(instancePath, "crash-reports");
      if (!api.fs.dirExists(crashDir)) return [];
      const files = api.fs.listDir(crashDir).filter(f => /\.txt$/i.test(f));
      files.sort();
      return files;
    } catch (e) {
      return [];
    }
  }

  function snapshotCrashFiles(instancePath) {
    const snap = {};
    const files = listCrashReportFiles(instancePath);
    for (let i = 0; i < files.length; i++) {
      snap[files[i]] = true;
    }
    return snap;
  }

  function findNewCrashFile(instancePath, initialFiles) {
    if (!instancePath || !initialFiles) return null;
    const files = listCrashReportFiles(instancePath);
    let candidate = null;
    for (let i = 0; i < files.length; i++) {
      if (!initialFiles[files[i]]) {
        candidate = files[i];
      }
    }
    return candidate ? api.fs.join(instancePath, "crash-reports", candidate) : null;
  }

  function findLatestCrashFile(instancePath) {
    const files = listCrashReportFiles(instancePath);
    return files.length > 0 ? api.fs.join(instancePath, "crash-reports", files[files.length - 1]) : null;
  }

  function isProtectedConfigFileName(name) {
    const lower = String(name || "").trim().replace(/[.\s]+$/g, "").toLowerCase();
    return lower === "instance.json" ||
      lower === ".zenith-installed.json" ||
      lower === "options.txt" ||
      lower === "servers.dat" ||
      /\.bak$/i.test(lower);
  }

  function hasUnsafePathCharsOrTraversal(raw) {
    if (typeof raw !== "string") return true;
    const s = raw.trim();
    if (!s || /[\x00-\x1f\x7f]/.test(s)) return true;
    if (s.indexOf(":") >= 0) return true;
    if (s.charAt(0) === "~" || /^[\\\/]/.test(s)) return true;
    const parts = s.replace(/\\/g, "/").split("/");
    for (let i = 0; i < parts.length; i++) {
      if (parts[i] === "..") return true;
    }
    return false;
  }

  function normalizeConfigSegments(raw) {
    if (hasUnsafePathCharsOrTraversal(raw)) return null;
    const parts = String(raw).trim().replace(/\\/g, "/").split("/");
    const clean = [];
    for (let i = 0; i < parts.length; i++) {
      const seg = parts[i];
      if (!seg || seg === ".") continue;
      if (seg === "..") return null;
      clean.push(seg);
    }
    if (clean.length === 0) return null;
    const first = clean[0].toLowerCase();
    if (first === "saves" || first === "mods" || first === "logs" || first === "crash-reports" || first === ".zenith_backups") {
      return null;
    }
    if (isProtectedConfigFileName(clean[clean.length - 1])) return null;
    return clean;
  }

  function isSafeConfigRef(raw) {
    return normalizeConfigSegments(raw) !== null;
  }

  function isStrictlyInsideDir(candidate, dir) {
    if (!candidate || !dir) return false;
    const normDir = String(dir).replace(/\\/g, "/").replace(/\/+$/, "");
    const normCand = String(candidate).replace(/\\/g, "/");
    if (!normDir || !normCand) return false;
    const parts = normCand.split("/");
    for (let i = 0; i < parts.length; i++) {
      if (parts[i] === "..") return false;
    }
    return normCand.toLowerCase().indexOf(normDir.toLowerCase() + "/") === 0;
  }

  function resolveSafeConfigTarget(instancePath, configRef) {
    if (!instancePath) return "";
    const segments = normalizeConfigSegments(configRef);
    if (!segments) return "";

    const first = segments[0].toLowerCase();
    const candidates = [];
    if (first === "config" || first === "defaultconfigs") {
      if (segments.length < 2) return "";
      const allowedDir = api.fs.join(instancePath, segments[0]);
      const full = api.fs.join.apply(api.fs, [instancePath].concat(segments));
      candidates.push({ path: full, root: allowedDir });
    } else {
      const configDir = api.fs.join(instancePath, "config");
      const nested = api.fs.join.apply(api.fs, [instancePath, "config"].concat(segments));
      candidates.push({ path: nested, root: configDir });
      if (segments.length === 1) {
        const defaultCfgDir = api.fs.join(instancePath, "defaultconfigs");
        candidates.push({ path: api.fs.join(defaultCfgDir, segments[0]), root: defaultCfgDir });
      }
    }

    for (let i = 0; i < candidates.length; i++) {
      const entry = candidates[i];
      if (!isStrictlyInsideDir(entry.path, entry.root)) continue;
      try {
        if (api.fs.exists(entry.path)) return entry.path;
      } catch (_) {}
    }
    return "";
  }

  function resolveSafeCrashReportPath(instancePath, savedPath) {
    if (!instancePath || typeof savedPath !== "string") return "";
    const raw = savedPath.trim();
    if (!raw || /[\x00-\x1f\x7f]/.test(raw) || !/\.txt$/i.test(raw)) return "";

    const crashDir = api.fs.join(instancePath, "crash-reports");
    const normCrashDir = String(crashDir).replace(/\\/g, "/").replace(/\/+$/, "");
    let normSaved = raw.replace(/\\/g, "/");
    if (normSaved.indexOf("./") === 0) normSaved = normSaved.slice(2);

    const parts = normSaved.split("/");
    for (let i = 0; i < parts.length; i++) {
      if (parts[i] === "..") return "";
    }

    let relName = "";
    if (normSaved.toLowerCase().indexOf("crash-reports/") === 0) {
      relName = normSaved.slice("crash-reports/".length);
    } else if (normSaved.toLowerCase().indexOf(normCrashDir.toLowerCase() + "/") === 0) {
      relName = normSaved.slice(normCrashDir.length + 1);
    } else {
      return "";
    }

    if (!relName || relName.indexOf("/") >= 0 || relName.indexOf("\\") >= 0 || relName.indexOf(":") >= 0) {
      return "";
    }
    const candidate = api.fs.join(crashDir, relName);
    return isStrictlyInsideDir(candidate, crashDir) ? candidate : "";
  }

  function scrubSecretsBeforeAi(text) {
    return String(text || "")
      .replace(/([a-zA-Z][a-zA-Z0-9+.-]*:\/\/)[^/\s:@]+:[^/\s@]+@/g, "$1[REDACTED]@")
      .replace(/(--(?:accessToken|uuid|username|xuid|clientId)(?:=|\s+))(?:"[^"]*"|'[^']*'|\S+)/gi, "$1[REDACTED]")
      .replace(/\b(accessToken|access_token|refreshToken|refresh_token|client_secret|clientSecret|apiKey|api_key|password|passwd|secret|token)\b(\s*[:=]\s*)(?:"[^"]*"|'[^']*'|\S+)/gi, "$1$2[REDACTED]")
      .replace(/\b(Authorization\s*[:=]\s*)(?:(?:Bearer|Basic|Token|Digest|ApiKey|Key)\s+)?(?:"[^"]*"|'[^']*'|\S+)/gi, "$1[REDACTED]")
      .replace(/\b(Bearer\s+)[A-Za-z0-9._~+/=-]{12,}/gi, "$1[REDACTED]")
      .replace(/\beyJ[A-Za-z0-9_-]{3,}\.[A-Za-z0-9_-]{3,}\.[A-Za-z0-9_-]{3,}\b/g, "[REDACTED_JWT]");
  }

  function toInstanceRelativePath(instancePath, fullPath) {
    if (!instancePath || !fullPath) return "";
    const normRoot = String(instancePath).replace(/\\/g, "/").replace(/\/+$/, "");
    const normFull = String(fullPath).replace(/\\/g, "/");
    if (normFull.toLowerCase().indexOf(normRoot.toLowerCase() + "/") === 0) {
      return normFull.slice(normRoot.length + 1);
    }
    return "";
  }

  function cleanId(raw) {
    return String(raw || "").trim().toLowerCase().replace(/^['"`\s]+|['"`\s,;:.]+$/g, "");
  }

  function isFabricApiSubmodule(id) {
    const c = cleanId(id);
    if (!c || c === "fabric-api" || c === "fabric-loader" || c === "fabric-language-kotlin" || c === "fabric-language-scala" || c === "fabric-carpet") return false;
    return c === "fabric-api-base" || c === "fabric-api-deprecated" || c === "fabric-renderer-indigo" || /^fabric-[a-z0-9-]+-v\d+$/.test(c);
  }

  function parseNumericVersionTuple(raw) {
    const m = /(\d+(?:\.\d+)*)/.exec(String(raw || ""));
    if (!m) return [];
    return m[1].split(".").map(n => parseInt(n, 10) || 0);
  }

  function compareNumericTuples(a, b) {
    const len = Math.max(a.length, b.length);
    for (let i = 0; i < len; i++) {
      const av = i < a.length ? a[i] : 0;
      const bv = i < b.length ? b[i] : 0;
      if (av !== bv) return av - bv;
    }
    return 0;
  }

  function scoreVersionRangeSpecificity(rawRange) {
    const s = String(rawRange || "").trim();
    if (!s || s === "*" || s.toLowerCase() === "any" || s.toLowerCase() === "any version") {
      return { rank: 0, tuple: [] };
    }

    // Exact Maven pin [1.2.3] or plain version 4.3.2145 or =4.3.2145
    if (/^\[[^,\]]+\]$/.test(s) || /^=?\s*\d+(?:\.\d+)*(?:-[A-Za-z0-9.+_-]+)?$/.test(s)) {
      return { rank: 4, tuple: parseNumericVersionTuple(s) };
    }

    // Bounded Maven interval [1.1.4, 1.1.7) or (1.0, 2.0]
    const mavenInterval = /^([\[(])\s*([^,\s\])]*)\s*,\s*([^,\s\])]*)\s*([\])])$/.exec(s);
    if (mavenInterval) {
      const hasLow = Boolean(mavenInterval[2]);
      const hasHigh = Boolean(mavenInterval[3]);
      if (hasLow && hasHigh) {
        return { rank: 3, tuple: parseNumericVersionTuple(mavenInterval[2]) };
      }
      if (hasLow || hasHigh) {
        return { rank: 2, tuple: parseNumericVersionTuple(mavenInterval[2] || mavenInterval[3]) };
      }
    }

    // SemVer / Fabric compound bounds: ">=1.1.4 <1.1.7" vs ">=4.3.2145"
    const hasLower = /(?:>=|>|\^|~)\s*\d/.test(s);
    const hasUpper = /(?:<=|<)\s*\d/.test(s);
    if (hasLower && hasUpper) {
      return { rank: 3, tuple: parseNumericVersionTuple(s) };
    }
    if (hasLower || hasUpper) {
      return { rank: 2, tuple: parseNumericVersionTuple(s) };
    }

    return { rank: 1, tuple: parseNumericVersionTuple(s) };
  }

  function pickStrictestVersionRange(ranges) {
    if (!Array.isArray(ranges) || ranges.length === 0) return "";
    let best = "";
    let bestScore = { rank: -1, tuple: [] };
    for (let i = 0; i < ranges.length; i++) {
      const cand = String(ranges[i] || "").trim();
      if (!cand) continue;
      const sc = scoreVersionRangeSpecificity(cand);
      if (sc.rank > bestScore.rank) {
        best = cand;
        bestScore = sc;
      } else if (sc.rank === bestScore.rank) {
        const cmp = compareNumericTuples(sc.tuple, bestScore.tuple);
        if (cmp > 0 || (cmp === 0 && (!best || cand.length < best.length))) {
          best = cand;
          bestScore = sc;
        }
      }
    }
    return best;
  }

  function buildModIdFileMap(enabledMods) {
    const map = Object.create(null);
    if (!Array.isArray(enabledMods)) return map;
    for (let i = 0; i < enabledMods.length; i++) {
      const m = enabledMods[i];
      if (!m) continue;
      const id = cleanId(m.id);
      if (!id || SYSTEM_IDS[id]) continue;
      if (!map[id]) map[id] = [];
      map[id].push(m);
    }
    return map;
  }

  function hasFabricApiInstalled(enabledMods) {
    if (!Array.isArray(enabledMods)) return false;
    for (let i = 0; i < enabledMods.length; i++) {
      const m = enabledMods[i];
      if (!m) continue;
      const id = cleanId(m.id);
      if (id === "fabric-api" || id === "fabric") return true;
      if (m.fileName && /^fabric-api[-_]/i.test(m.fileName)) return true;
    }
    return false;
  }

  function normKey(raw) {
    return cleanId(raw).replace(/[-_.]/g, "");
  }

  function buildModIndex(mods) {
    const exactId = Object.create(null);
    const normId = Object.create(null);
    const exactName = Object.create(null);
    const normName = Object.create(null);
    const exactStem = Object.create(null);
    const entries = [];
    if (Array.isArray(mods)) {
      for (let i = 0; i < mods.length; i++) {
        const m = mods[i];
        if (!m) continue;
        const cid = cleanId(m.id);
        if (cid) {
          if (!exactId[cid]) exactId[cid] = m;
          const nid = cid.replace(/[-_.]/g, "");
          if (nid && !normId[nid]) normId[nid] = m;
        }
        const cname = cleanId(m.name);
        if (cname) {
          if (!exactName[cname]) exactName[cname] = m;
          const nname = cname.replace(/[-_.]/g, "");
          if (nname && !normName[nname]) normName[nname] = m;
        }
        const stem = cleanId((m.fileName || "").replace(/\.jar(\.disabled)?$/i, ""));
        if (stem && !exactStem[stem]) exactStem[stem] = m;
        const jarNorm = stem ? stem.replace(/[-_.]/g, "") : "";
        if (jarNorm) entries.push({ mod: m, jarNorm: jarNorm });
      }
    }
    return { isModIndex: true, exactId: exactId, normId: normId, exactName: exactName, normName: normName, exactStem: exactStem, entries: entries };
  }

  function matchMod(token, modsOrIndex) {
    const clean = cleanId(token);
    if (!clean || clean.length < 2 || SYSTEM_IDS[clean]) return null;
    const stripped = clean.replace(/[-_.]/g, "");
    if (!stripped) return null;
    const idx = (modsOrIndex && modsOrIndex.isModIndex) ? modsOrIndex : buildModIndex(modsOrIndex);

    const direct = idx.exactId[clean] || idx.normId[stripped] || idx.exactName[clean] || idx.normName[stripped] || idx.exactStem[clean];
    if (direct) return direct;

    const entries = idx.entries;
    for (let i = 0; i < entries.length; i++) {
      if (entries[i].jarNorm.indexOf(stripped) === 0) return entries[i].mod;
    }

    if (stripped.length >= 4) {
      for (let i = 0; i < entries.length; i++) {
        if (entries[i].jarNorm.indexOf(stripped) >= 0) return entries[i].mod;
      }
    }
    return null;
  }

  function extractStackSuspects(blob, modsOrIndex) {
    const modIndex = (modsOrIndex && modsOrIndex.isModIndex) ? modsOrIndex : buildModIndex(modsOrIndex);
    const found = [];
    const seenIds = Object.create(null);
    const triedTokens = Object.create(null);
    function pushMod(mod) {
      if (!mod) return;
      const key = mod.fileName || mod.id;
      if (seenIds[key]) return;
      seenIds[key] = true;
      found.push(mod);
    }
    function tryMatch(token) {
      const clean = cleanId(token);
      if (!clean || clean.length < 2 || triedTokens[clean]) return null;
      triedTokens[clean] = true;
      return matchMod(clean, modIndex);
    }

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
        pushMod(tryMatch(m[1]));
        if (found.length >= 5) return found;
      }
    }

    const stackRe = /\bat\s+([A-Za-z0-9_$.]+)\(/g;
    let sm;
    let scannedFrames = 0;
    while ((sm = stackRe.exec(blob)) !== null && scannedFrames < 90) {
      scannedFrames++;
      const parts = sm[1].split(".");
      for (let i = 0; i < Math.min(parts.length - 1, 5); i++) {
        const seg = cleanId(parts[i]);
        if (seg.length < 3 || STACK_BLACKLIST[seg] || triedTokens[seg]) continue;
        triedTokens[seg] = true;
        const matched = matchMod(seg, modIndex);
        if (matched) {
          pushMod(matched);
          if (found.length >= 4) return found;
        }
      }
    }
    return found;
  }

  function isNoisyWarningLine(line, rawLine) {
    if (/^\[DEBUG\]/i.test(line)) return true;
    if (/RealmsAvailability|RealmsDataFetcher|realmsclient|com\.mojang\.realms/i.test(line)) return true;
    if (/Win32_PerfRawData_PerfOS_PagingFile|oshi\.util\.platform\.windows|Failed to access Pdh/i.test(line)) return true;
    if (/patreon:\s*Read timed out|SocketTimeoutException|UpdateChecker|version check/i.test(line)) return true;
    if (/Cowardly refusing to send event\s+.+\s+to a broken mod state/i.test(line)) return true;
    if (/is missing mods\.toml file/i.test(line)) return true;
    if (/(?:\[[^\]]*\/INFO\]|level="INFO")/i.test(rawLine || line)) {
      return !/Crash report saved|Saved crash report|Incompatible mods found|Stopping!|Minecraft has crashed|FATAL/i.test(line);
    }
    if (/\[[^\]]*\/WARN\]/i.test(line)) {
      return !/FATAL|OutOfMemoryError|UnsupportedClassVersionError|ModLoadingException|ModResolutionException|MixinApplyError|Incompatible mods found/i.test(line);
    }
    return false;
  }

  function sanitizeLogLine(rawLine) {
    return String(rawLine || "")
      .replace(/<\/?log4j:[^>]*>/gi, " ")
      .replace(/<!\[CDATA\[|\]\]>/g, " ")
      .replace(/\u00a7[0-9a-fk-or]/gi, "")
      .trim();
  }

  function extractKeyLines(blob) {
    const lines = String(blob || "").split(/\r?\n/);
    const rawLines = lines.length > 1800 ? lines.slice(0, 900).concat(lines.slice(-900)) : lines;
    const evidence = [];
    const hits = [];
    const seen = Object.create(null);
    let suppressStack = false;
    for (let i = 0; i < rawLines.length; i++) {
      const rawLine = rawLines[i];
      const line = sanitizeLogLine(rawLine);
      if (!line) {
        suppressStack = false;
        continue;
      }

      if (/^\[[^\]]+\]|^----\s/.test(line) || /^<log4j:Event/i.test(rawLine.trim())) {
        suppressStack = false;
      }

      if (isNoisyWarningLine(line, rawLine)) {
        suppressStack = true;
        continue;
      }

      if (suppressStack && (/^\s+at\s+/.test(rawLine) || /^(?:at |java\.lang\.NullPointerException|java\.net\.SocketTimeoutException|Caused by:|Suppressed:|\.\.\. \d+ more)/.test(line))) {
        continue;
      }

      suppressStack = false;
      const root = /Caused by:|Failure message:|Mod ID:\s*'|Mod [^\r\n]{1,150} requires |insufficient memory for the Java Runtime|Native memory allocation|\bOutOfMemoryError\b|UnsupportedClassVersionError|UnsatisfiedLinkError|GLFW error|No space left on device|zip END header/i.test(line);
      if (!root && hits.length >= 12) continue;
      if (root || /FATAL|CRITICAL|\[[^\]]*\/ERROR\]|level="FATAL"|Error:|Exception|Caused by:|Missing or unsupported mandatory dependencies:|Missing|Incompatible|MixinApplyError|MixinTransformerError|Critical injection failure|@Mixin|UnsupportedClassVersionError|ModResolutionException|ModLoadingException|Failure message:|Mod ID:\s*'|Crash report saved to|Saved crash report to|Unrecognized(?: VM)? option|Suspected Mod|GLFW error/i.test(line)) {
        const clipped = line.length > 220 ? line.slice(0, 217) + "..." : line;
        const dedupKey = clipped.replace(/^(?:\[[^\]]+\]\s*)+(?::\s*)?/, "").toLowerCase();
        if (!seen[dedupKey]) {
          seen[dedupKey] = true;
          if (root) evidence.push(clipped);
          else if (hits.length < 12) hits.push(clipped);
          if (evidence.length === 12) break;
        }
      }
    }
    return evidence.concat(hits).slice(0, 12);
  }

  function safeAuditMods(instanceId) {
    try {
      return api.instances.auditMods(instanceId);
    } catch (e) {
      api.log.warn("Crash Doctor mod audit skipped: " + e);
      return null;
    }
  }

  function formatJavaLabel(j) {
    const ver = j.versionText ? j.versionText : ("Java " + j.majorVersion);
    const arch = j.architecture ? (" " + j.architecture) : "";
    return "Java " + j.majorVersion + " (" + ver + arch + ") | " + j.path;
  }

  function refreshJavaCandidatesAsync(report) {
    try {
      api.java.listInstalled().then(list => {
        if (!Array.isArray(list)) return;
        const validList = list.filter(j => j && j.path && j.isValid !== false);
        const targetMajor = report.preferredJavaMajor || api.java.getRecommendedMajor(report.instanceVersion);
        const sorted = validList.slice().sort((a, b) => {
          const aMatch = a.majorVersion === targetMajor ? 0 : 1;
          const bMatch = b.majorVersion === targetMajor ? 0 : 1;
          if (aMatch !== bMatch) return aMatch - bMatch;
          const aZenith = a.source === "ZenithRuntime" ? 0 : 1;
          const bZenith = b.source === "ZenithRuntime" ? 0 : 1;
          if (aZenith !== bZenith) return aZenith - bZenith;
          return (b.majorVersion || 0) - (a.majorVersion || 0);
        });

        const map = {};
        const labels = [];
        for (let i = 0; i < sorted.length; i++) {
          const lbl = formatJavaLabel(sorted[i]);
          map[lbl] = sorted[i];
          labels.push(lbl);
        }

        report.javaMap = map;
        report.javaLabels = labels;
        if (!report.selectedJavaLabel || !map[report.selectedJavaLabel]) {
          report.selectedJavaLabel = labels.length > 0 ? labels[0] : "";
        }
        syncAllViews(report);
      }).catch(() => {});
    } catch (_) {}
  }

  function buildCausesFromInputs(report, blob, enabledMods, instSettings) {
    const inst = api.instances.getById(report.instanceId) || {
      id: report.instanceId,
      name: report.instanceName,
      version: report.instanceVersion,
      loaderType: report.loaderType,
      path: report.instancePath
    };
    const exitCode = report.exitCode;
    const crashPath = report.crashReportPath;
    const audit = report.audit;
    const causes = [];
    const addedCauseIds = {};
    let hasJavaIssue = false;

    function pushCause(cause) {
      if (addedCauseIds[cause.ruleId]) return;
      addedCauseIds[cause.ruleId] = true;
      causes.push(cause);
    }

    const modIndex = buildModIndex(enabledMods);
    const modIdFileMap = buildModIdFileMap(enabledMods);
    const fabricApiInstalled = hasFabricApiInstalled(enabledMods);
    const seenMissingDepInstallIds = {};
    const pendingDepsByModId = Object.create(null);
    const incompatibleFiles = {};
    const incompatibleModIds = {};

    function queueMissingDependency(srcLabel, srcFileName, srcModId, rawDepId, versionRange, actualVersion) {
      const depId = cleanId(rawDepId);
      if (!depId || SYSTEM_IDS[depId]) return;

      const resolvedKey = isFabricApiSubmodule(depId) && !fabricApiInstalled ? "fabric-api" : depId;
      let entry = pendingDepsByModId[resolvedKey];
      if (!entry) {
        entry = {
          depId: depId,
          resolvedKey: resolvedKey,
          requesters: [],
          seenRequesters: Object.create(null),
          ranges: [],
          actualVersions: [],
          primarySrcLabel: srcLabel,
          primarySrcFileName: srcFileName || "",
          primarySrcModId: srcModId || ""
        };
        pendingDepsByModId[resolvedKey] = entry;
      }

      const reqKey = (srcFileName || srcModId || srcLabel || "mod").toLowerCase();
      if (!entry.seenRequesters[reqKey]) {
        entry.seenRequesters[reqKey] = true;
        entry.requesters.push({ label: srcLabel, fileName: srcFileName || "", modId: srcModId || "" });
      }
      if (versionRange && String(versionRange).trim()) {
        entry.ranges.push(String(versionRange).trim());
      }
      if (actualVersion && String(actualVersion).trim()) {
        entry.actualVersions.push(String(actualVersion).trim());
      }
      if (!entry.primarySrcFileName && srcFileName) {
        entry.primarySrcFileName = srcFileName;
        entry.primarySrcLabel = srcLabel;
        entry.primarySrcModId = srcModId || "";
      }
    }

    function flushMissingDependencies() {
      const keys = Object.keys(pendingDepsByModId);
      for (let i = 0; i < keys.length; i++) {
        const entry = pendingDepsByModId[keys[i]];
        const strictestRange = pickStrictestVersionRange(entry.ranges);
        const requesterLabels = entry.requesters.map(r => r.label).filter(Boolean);
        const srcSummary = requesterLabels.length > 1
          ? requesterLabels.slice(0, 2).join(", ") + (requesterLabels.length > 2 ? " +" + (requesterLabels.length - 2) : "")
          : (entry.primarySrcLabel || "mod");

        const installedList = modIdFileMap[entry.resolvedKey] || [];
        const installedHint = installedList.length > 0
          ? " (" + entry.resolvedKey + " -> " + installedList.map(m => m.fileName + (m.version ? " [" + m.version + "]" : "")).join(", ") + ")"
          : (entry.actualVersions.length > 0 ? " (installed: " + entry.actualVersions[0] + ")" : "");
        const depDisplay = strictestRange && strictestRange !== "*"
          ? entry.depId + " " + strictestRange + installedHint
          : entry.depId + installedHint;

        pushMissingDependencyCause(
          srcSummary,
          entry.primarySrcFileName,
          entry.primarySrcModId,
          entry.depId,
          strictestRange,
          depDisplay
        );
      }
    }

    function pushMissingDependencyCause(srcLabel, srcFileName, srcModId, rawDepId, versionRange, depDisplayOverride) {
      const depId = cleanId(rawDepId);
      if (!depId || SYSTEM_IDS[depId]) return;
      const depDisplay = depDisplayOverride || (versionRange && versionRange !== "*" ? depId + " " + versionRange : depId);

      if (isFabricApiSubmodule(depId)) {
        if (fabricApiInstalled) {
          const key = srcFileName || srcModId || srcLabel;
          const ruleId = "fabric_sub_incompat:" + key;
          const fixes = [];
          if (srcFileName) {
            fixes.push({
              id: "reinstall:" + srcFileName,
              causeRuleId: ruleId,
              kind: "reinstall_mod",
              modFileName: srcFileName,
              modId: srcModId || "",
              modName: srcLabel,
              style: "primary",
              labelKey: "fix_reinstall_mod",
              labelArgs: [inst.version, inst.loaderType]
            });
            fixes.push({
              id: "disable:" + srcFileName,
              causeRuleId: ruleId,
              kind: "disable_mod",
              modFileName: srcFileName,
              modName: srcLabel,
              style: "sub",
              labelKey: "fix_disable_mod",
              labelArgs: [srcLabel]
            });
          } else {
            fixes.push({ id: "open_mods:dep", causeRuleId: ruleId, kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
          }
          pushCause({
            ruleId: ruleId,
            titleKey: "r_mod_fabric_sub_t",
            titleArgs: [srcLabel, depId],
            descKey: "r_mod_fabric_sub_d",
            descArgs: [srcLabel, depId, inst.version || ""],
            fixes: fixes
          });
          return;
        }

        if (seenMissingDepInstallIds["fabric-api"]) return;
        seenMissingDepInstallIds["fabric-api"] = true;
        const ruleId = "mod_missing_dep:fabric-api";
        const fixes = [
          {
            id: "install_dep:fabric-api",
            causeRuleId: ruleId,
            kind: "install_dependency",
            depModId: "fabric-api",
            projectId: FABRIC_API_MODRINTH_ID,
            requesterFileName: srcFileName || "",
            versionRange: "",
            style: "primary",
            labelKey: "fix_install_dep",
            labelArgs: ["fabric-api"]
          }
        ];
        if (srcFileName) {
          fixes.push({ id: "disable:" + srcFileName, causeRuleId: ruleId, kind: "disable_mod", modFileName: srcFileName, modName: srcLabel, style: "sub", labelKey: "fix_disable_mod", labelArgs: [srcLabel] });
        } else {
          fixes.push({ id: "open_mods:dep", causeRuleId: ruleId, kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
        }
        pushCause({
          ruleId: ruleId,
          titleKey: "r_mod_missing_t",
          titleArgs: [srcLabel, "fabric-api"],
          descKey: "r_mod_missing_d",
          descArgs: [srcLabel, "fabric-api"],
          fixes: fixes
        });
        return;
      }

      if (seenMissingDepInstallIds[depId]) return;
      seenMissingDepInstallIds[depId] = true;
      const ruleId = "mod_missing_dep:" + depId;
      const fixes = [
        {
          id: "install_dep:" + depId,
          causeRuleId: ruleId,
          kind: "install_dependency",
          depModId: depId,
          projectId: depId === "fabric-api" ? FABRIC_API_MODRINTH_ID : "",
          requesterFileName: srcFileName || "",
          versionRange: depId === "fabric-api" ? "" : (versionRange || ""),
          style: "primary",
          labelKey: "fix_install_dep",
          labelArgs: [depId]
        }
      ];
      if (srcFileName) {
        fixes.push({ id: "disable:" + srcFileName, causeRuleId: ruleId, kind: "disable_mod", modFileName: srcFileName, modName: srcLabel, style: "sub", labelKey: "fix_disable_mod", labelArgs: [srcLabel] });
      } else {
        fixes.push({ id: "open_mods:dep", causeRuleId: ruleId, kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
      }
      pushCause({
        ruleId: ruleId,
        titleKey: "r_mod_missing_t",
        titleArgs: [srcLabel, depId],
        descKey: "r_mod_missing_d",
        descArgs: [srcLabel, depDisplay],
        fixes: fixes
      });
    }
    if (audit && Array.isArray(audit.issues)) {
      for (let i = 0; i < audit.issues.length; i++) {
        const iss = audit.issues[i];
        if (iss && (iss.kind === "WrongLoader" || iss.kind === "IncompatibleMinecraftVersion")) {
          if (iss.fileName) incompatibleFiles[iss.fileName] = true;
          const cid = cleanId(iss.modId);
          if (cid) incompatibleModIds[cid] = true;
        }
      }
    }

    // 0. Loader version mismatch from logs (e.g. "Mod X requires forge 47.4.18 or above ... Currently, forge is 47.4.4")
    (function detectLoaderVersionMismatches() {
      const LOADER_NAMES = {
        forge: "Forge",
        neoforge: "NeoForge",
        neoforged: "NeoForge",
        fabricloader: "Fabric Loader",
        "fabric-loader": "Fabric Loader",
        quilt_loader: "Quilt Loader",
        "quilt-loader": "Quilt Loader"
      };
      const byLoader = Object.create(null);
      function recordLoaderReq(rawLoader, srcMod, reqRange, curVer) {
        const lid = cleanId(rawLoader);
        if (!LOADER_NAMES[lid]) return;
        const key = lid === "neoforged" ? "neoforge" : (lid === "fabric-loader" ? "fabricloader" : (lid === "quilt-loader" ? "quilt_loader" : lid));
        const entry = byLoader[key] || (byLoader[key] = { id: key, name: LOADER_NAMES[key], mods: [], seenMods: Object.create(null), required: "", current: "" });
        const sm = cleanId(srcMod);
        if (sm && !SYSTEM_IDS[sm] && !entry.seenMods[sm]) {
          entry.seenMods[sm] = true;
          entry.mods.push(sm);
        }
        const rr = String(reqRange || "").trim();
        if (rr && (!entry.required || rr.length < entry.required.length)) entry.required = rr;
        const cv = String(curVer || "").trim();
        if (cv && !entry.current) entry.current = cv;
      }

      const fmlLoaderRe = /Mod ID:\s*'(forge|neoforge|neoforged|fabricloader|fabric-loader|quilt_loader|quilt-loader)',\s*Requested by:\s*'([^']+)'(?:,\s*Expected range:\s*'([^']*)')?(?:,\s*Actual version:\s*'([^']*)')?/gi;
      let m;
      while ((m = fmlLoaderRe.exec(blob)) !== null) {
        recordLoaderReq(m[1], m[2], m[3], m[4]);
      }

      const currentByLoader = Object.create(null);
      const curRe = /Currently,\s+(forge|neoforge|neoforged|fabricloader|fabric-loader|quilt_loader|quilt-loader)\s+is\s+([^\r\n]+)/gi;
      while ((m = curRe.exec(blob)) !== null) {
        const k = cleanId(m[1]);
        if (!currentByLoader[k]) currentByLoader[k] = String(m[2] || "").trim();
      }

      const proseLoaderRe = /\bMod\s+(?!')(?!loading\b)([A-Za-z0-9_-]+)\s+requires\s+(forge|neoforge|neoforged)\s+([^\r\n]+)/gi;
      while ((m = proseLoaderRe.exec(blob)) !== null) {
        const lid = cleanId(m[2]);
        recordLoaderReq(lid, m[1], m[3], currentByLoader[lid] || "");
      }

      const fabricLoaderRe = /Mod\s+'[^']+'\s+\(([A-Za-z0-9_-]+)\)[^\r\n]*?requires\s+version\s+([^\r\n]+?)\s+of\s+(?:'[^']+'\s+\()?(fabricloader|fabric-loader|quilt_loader|quilt-loader)\)?(?:[^\r\n]*?present:\s*([^\r\n!]+))?/gi;
      while ((m = fabricLoaderRe.exec(blob)) !== null) {
        recordLoaderReq(m[3], m[1], m[2], m[4] || "");
      }

      Object.keys(byLoader).forEach(k => {
        const info = byLoader[k];
        const modsText = info.mods.length > 0 ? info.mods.slice(0, 4).join(", ") + (info.mods.length > 4 ? "..." : "") : "mods";
        const reqText = info.required || "newer";
        const curText = info.current || inst.loaderVersion || "?";
        const fixes = [
          { id: "open_settings:loader:" + info.id, kind: "open_settings", tab: "Settings", style: "primary", labelKey: "btn_open_settings", labelArgs: [] }
        ];
        if (info.mods.length === 1) {
          const singleMod = matchMod(info.mods[0], modIndex);
          if (singleMod) {
            fixes.push({ id: "disable:" + singleMod.fileName, kind: "disable_mod", modFileName: singleMod.fileName, modName: singleMod.name, style: "sub", labelKey: "fix_disable_mod", labelArgs: [singleMod.name] });
          } else {
            fixes.push({ id: "open_mods:loader:" + info.id, kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
          }
        } else {
          fixes.push({ id: "open_mods:loader:" + info.id, kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
        }
        pushCause({
          ruleId: "loader_version:" + info.id,
          titleKey: "r_loader_ver_t",
          titleArgs: [info.name, reqText, curText],
          descKey: "r_loader_ver_d",
          descArgs: [modsText, info.name],
          fixes: fixes
        });
      });
    })();

    // 1. Whole-modpack mismatch (run before log rules because wrong loader/MC makes all log errors noise).
    // Individual static-audit issues are deferred until after log-based crash detectors so explicit crash
    // causes (like outdated Forge/Fabric loader or FML dependency errors) aren't buried under unrelated cards.
    if (audit && audit.isWholeModpackMismatch) {
      const targetMc = audit.dominantMinecraftVersion || inst.version;
      const targetLoader = audit.dominantLoader || inst.loaderType;
      const targetSummary = [targetMc, targetLoader].filter(Boolean).join(" ") || targetLoader || targetMc;
      report.preferredJavaMajor = api.java.getRecommendedMajor(targetMc);
      pushCause({
        ruleId: "modpack_mismatch",
        titleKey: "r_modpack_mismatch_t",
        titleArgs: [inst.version + " " + inst.loaderType, audit.incompatibleModsCount, audit.totalEnabledMods, targetSummary],
        descKey: "r_modpack_mismatch_d",
        descArgs: [inst.version + " " + inst.loaderType, audit.incompatibleModsCount, audit.totalEnabledMods, targetSummary],
        fixes: [
          {
            id: "switch_profile:" + targetMc + ":" + targetLoader,
            kind: "switch_profile_target",
            targetMc: targetMc,
            targetLoader: targetLoader,
            style: "primary",
            labelKey: "fix_switch_profile",
            labelArgs: [targetMc, targetLoader]
          },
          {
            id: "bulk_preview:" + inst.version + ":" + inst.loaderType,
            kind: "bulk_update_preview",
            targetMc: inst.version,
            targetLoader: inst.loaderType,
            style: "sub",
            labelKey: "fix_bulk_update",
            labelArgs: [inst.version, inst.loaderType]
          }
        ]
      });
    }

    // 2. Java compatibility / OpenJ9 / 32-bit / Invalid JVM flag
    const javaRequirement = /Mod '[^'\r\n]+' \([^)]+\)[^\r\n]*requires version (\d{1,2}) or later of [^\r\n]*\(java\)/i.exec(blob);
    const classVerMatch = /UnsupportedClassVersionError:[^\r\n]*class file version (\d+)/i.exec(blob)
      || /Unsupported class file major version (\d+)/i.exec(blob);
    if (classVerMatch || javaRequirement) {
      hasJavaIssue = true;
      const major = classVerMatch ? parseInt(classVerMatch[1], 10) : Number(javaRequirement[1]) + 44;
      const requiredJava = major >= 46 ? Math.max(8, major - 44) : 17;
      report.preferredJavaMajor = requiredJava;
      pushCause({
        ruleId: "java_too_old",
        isJavaCause: true,
        requiredJava: requiredJava,
        titleKey: "r_java_old_t",
        titleArgs: [requiredJava],
        descKey: "r_java_old_d",
        descArgs: [requiredJava, major],
        fixes: [
          { id: "reset_java:" + requiredJava, kind: "reset_java", style: "primary", labelKey: "fix_reset_java", labelArgs: [] },
          { id: "download_java:" + requiredJava, kind: "download_java", majorVersion: requiredJava, style: "sub", labelKey: "fix_download_java", labelArgs: [requiredJava] }
        ]
      });
    }

    if (/java\.lang\.ClassCastException:\s*(?:java\.base\/jdk|class jdk\.)/i.test(blob) ||
      /ManifestEntryVerifier/i.test(blob) ||
      /NoSuchFieldException:\s*ucp/i.test(blob) ||
      /Unable to make protected final java\.lang\.Class/i.test(blob)) {
      hasJavaIssue = true;
      report.preferredJavaMajor = 8;
      pushCause({
        ruleId: "java_too_new",
        isJavaCause: true,
        requiredJava: 8,
        titleKey: "r_java_high_t",
        titleArgs: [],
        descKey: "r_java_high_d",
        descArgs: [],
        fixes: [
          { id: "reset_java:8", kind: "reset_java", style: "primary", labelKey: "fix_reset_java", labelArgs: [] },
          { id: "download_java:8", kind: "download_java", majorVersion: 8, style: "sub", labelKey: "fix_download_java", labelArgs: [8] }
        ]
      });
    }

    if (/Open J9 is not supported|OpenJ9 is incompatible|\.J9VMInternals\./i.test(blob)) {
      hasJavaIssue = true;
      const recMajor = api.java.getRecommendedMajor(inst.version);
      report.preferredJavaMajor = recMajor;
      pushCause({
        ruleId: "java_openj9",
        isJavaCause: true,
        requiredJava: recMajor,
        titleKey: "r_java_openj9_t",
        titleArgs: [],
        descKey: "r_java_openj9_d",
        descArgs: [],
        fixes: [
          { id: "reset_java:openj9", kind: "reset_java", style: "primary", labelKey: "fix_reset_java", labelArgs: [] },
          { id: "download_java:" + recMajor, kind: "download_java", majorVersion: recMajor, style: "sub", labelKey: "fix_download_java", labelArgs: [recMajor] }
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
          { id: "clear_jvm", kind: "clear_jvm_args", style: "sub", labelKey: "fix_clear_jvm_args", labelArgs: [] }
        ]
      });
    }

    if (/Invalid maximum heap size|Could not reserve enough space for .* object heap/i.test(blob)) {
      hasJavaIssue = true;
      const recMajor = api.java.getRecommendedMajor(inst.version);
      report.preferredJavaMajor = recMajor;
      pushCause({
        ruleId: "java_32bit",
        isJavaCause: true,
        requiredJava: recMajor,
        titleKey: "r_java_32bit_t",
        titleArgs: [],
        descKey: "r_java_32bit_d",
        descArgs: [],
        fixes: [
          { id: "reset_java:32bit", kind: "reset_java", style: "primary", labelKey: "fix_reset_java", labelArgs: [] },
          { id: "download_java:" + recMajor, kind: "download_java", majorVersion: recMajor, style: "sub", labelKey: "fix_download_java", labelArgs: [recMajor] }
        ]
      });
    }

    // 3. Out of memory (Heap vs Direct Buffer)
    // Keep JVM flags (e.g. HeapDumpOnOutOfMemoryError) and OS kills out of heap diagnostics.
    function diagnostic(id, settings) {
      const fixes = [];
      if (settings) fixes.push({ id: "open_settings:" + id, kind: "open_settings", tab: "Settings", style: "sub", labelKey: "btn_open_settings", labelArgs: [] });
      fixes.push({ id: "open_logs:" + id, kind: "open_logs", style: "sub", labelKey: "btn_open_logs", labelArgs: [] });
      pushCause({ ruleId: id, titleKey: "r_" + id + "_t", titleArgs: [], descKey: "r_" + (id === "oom_direct" ? "oom_native" : id) + "_d", descArgs: [], fixes: fixes });
    }
    if (/No space left on device|not enough space on the disk|Недостаточно места на диске|Disk quota exceeded/i.test(blob)) {
      diagnostic("disk_full", false);
    } else if (/ZipException:.*(?:END header not found|invalid (?:CEN|LOC)|error in opening zip|invalid entry CRC)|Invalid or corrupt jarfile|zip file is empty/i.test(blob)) {
      diagnostic("broken_archive", false);
    }
    if (/UnsatisfiedLinkError:|Failed to locate library:.*(?:lwjgl|glfw|openal)/i.test(blob)) {
      diagnostic("native_library", true);
    }
    if (/\bOutOfMemoryError:[^\r\n]*direct buffer memory/i.test(blob)) {
      diagnostic("oom_direct", true);
    } else if (/insufficient memory for the Java Runtime|Native memory allocation .*failed|out of physical RAM|paging file is too small|\bOutOfMemoryError:.*(?:native thread|Metaspace|Compressed class space|native memory)/i.test(blob)) {
      diagnostic("oom_native", true);
    } else if (/\bOutOfMemoryError(?:\s*:\s*(?:Java heap space|GC overhead limit exceeded)|[ \t]*$)|Too small maximum heap/im.test(blob)) {
      const curRam = instSettings.effectiveRamMb || 2048;
      const sysMb = instSettings.systemMemoryMb || 8192;
      const maxSafe = Math.max(0, sysMb - 1024);
      const step1 = Math.min(maxSafe, curRam < 3072 ? 4096 : curRam + 1024);
      const fixes = [];
      if (step1 > curRam) {
        fixes.push({ id: "ram:" + step1, kind: "set_ram", ramMb: step1, style: "primary", labelKey: "fix_ram", labelArgs: [step1] });
      }
      const heavyMod = enabledMods.find(m => /distant.?horizons|alexs|physics|create|iris|oculus/i.test(m.id + " " + m.fileName));
      if (heavyMod) {
        fixes.push({ id: "disable:" + heavyMod.fileName, kind: "disable_mod", modFileName: heavyMod.fileName, modName: heavyMod.name, style: "sub", labelKey: "fix_disable_mod", labelArgs: [heavyMod.name] });
      } else {
        fixes.push({ id: "open_settings:oom", kind: "open_settings", tab: "Settings", style: "sub", labelKey: "btn_open_settings", labelArgs: [] });
      }
      pushCause({ ruleId: "oom_heap", titleKey: "r_oom_heap_t", titleArgs: [], descKey: "r_oom_heap_d", descArgs: [curRam, sysMb], fixes: fixes.slice(0, 2) });
    }

    // 4. OptiFine / Sodium / Embeddium / Rubidium incompatibility
    const hasOptiFineMod = enabledMods.some(m => /optifine|optifabric/i.test((m.id || "") + " " + (m.fileName || "")));
    const hasSodiumFamilyMod = enabledMods.some(m => /^(?:sodium|iris|embeddium|rubidium|oculus)$/i.test(cleanId(m.id)) || /(?:sodium|iris|embeddium|rubidium|oculus)/i.test(m.fileName || ""));
    if (/Invalid Services found OptiFine/i.test(blob) ||
      (/OptiFine/i.test(blob) && /(InvalidLauncherSetupException|Sodium|Iris|Embeddium|Rubidium|Oculus|SpriteContents|RenderSystem\.getBackendDescription|BakedQuad|ProxyTicketManager|Jade|Performant)/i.test(blob)) ||
      (hasOptiFineMod && hasSodiumFamilyMod)) {
      const optiMod = enabledMods.find(m => /optifine|optifabric/i.test(m.id + " " + m.fileName));
      const partnerMod = enabledMods.find(m => /sodium|iris|embeddium|rubidium|oculus|jade|twilightforest/i.test(m.id + " " + m.fileName));
      const fixes = [];
      if (optiMod) fixes.push({ id: "disable:" + optiMod.fileName, kind: "disable_mod", modFileName: optiMod.fileName, modName: optiMod.name, style: "primary", labelKey: "fix_disable_mod", labelArgs: [optiMod.name] });
      if (partnerMod) fixes.push({ id: "disable:" + partnerMod.fileName, kind: "disable_mod", modFileName: partnerMod.fileName, modName: partnerMod.name, style: "sub", labelKey: "fix_disable_mod", labelArgs: [partnerMod.name] });
      if (fixes.length < 2) fixes.push({ id: "open_mods:optifine", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
      pushCause({ ruleId: "optifine_conflict", titleKey: "r_optifine_t", titleArgs: [], descKey: "r_optifine_d", descArgs: [], fixes: fixes.slice(0, 2) });
    }

    // 5. Explicit Mod Conflicts from logs (suppressed during whole-modpack mismatch or system IDs)
    if (!addedCauseIds["modpack_mismatch"]) {
      const conflictMatch = /Found conflicting mods:\s*([A-Za-z0-9_-]+)\s+conflicts with\s+([A-Za-z0-9_-]+)/i.exec(blob)
        || /([A-Za-z0-9_-]+)\s+(?:conflicts|is incompatible) with\s+(?:any version of\s+)?mod\s+'?([A-Za-z0-9_-]+)'?/i.exec(blob)
        || /Mod\s+'[^']+'\s+\(([A-Za-z0-9_-]+)\)[^.\r\n]*conflicts with[^.\r\n]*'([A-Za-z0-9_-]+)'/i.exec(blob);
      if (conflictMatch && !SYSTEM_IDS[cleanId(conflictMatch[1])] && !SYSTEM_IDS[cleanId(conflictMatch[2])]) {
        const m1 = matchMod(conflictMatch[1], modIndex);
        const m2 = matchMod(conflictMatch[2], modIndex);
        if (m1 || m2) {
          const name1 = m1 ? m1.name : conflictMatch[1];
          const name2 = m2 ? m2.name : conflictMatch[2];
          const fixes = [];
          if (m1) fixes.push({ id: "disable:" + m1.fileName, kind: "disable_mod", modFileName: m1.fileName, modName: m1.name, style: "primary", labelKey: "fix_disable_mod", labelArgs: [m1.name] });
          if (m2 && (!m1 || m2.fileName !== m1.fileName)) {
            fixes.push({ id: "disable:" + m2.fileName, kind: "disable_mod", modFileName: m2.fileName, modName: m2.name, style: "sub", labelKey: "fix_disable_mod", labelArgs: [m2.name] });
          }
          if (fixes.length < 2) fixes.push({ id: "open_mods:conflict", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
          pushCause({ ruleId: "mod_conflict", titleKey: "r_mod_conflict_t", titleArgs: [name1, name2], descKey: "r_mod_conflict_d", descArgs: [], fixes: fixes.slice(0, 2) });
        }
      }
    }

    // 6. Missing / Incompatible Dependency from logs (excluding system IDs and broken-version mods!)
    if (!addedCauseIds["modpack_mismatch"]) {
      const logDepPairs = [];
      const seenLogDeps = {};
      function addLogDep(srcId, depId, range, actualVer) {
        const s = cleanId(srcId);
        const d = cleanId(depId);
        if (!d || SYSTEM_IDS[d] || SYSTEM_IDS[s]) return;
        const key = s + ":" + d + ":" + String(range || "").trim();
        if (seenLogDeps[key]) return;
        seenLogDeps[key] = true;
        logDepPairs.push({ srcId: s, depId: d, range: String(range || "").trim(), actual: String(actualVer || "").trim() });
      }

      // 6a. Forge / NeoForge FML structured dependency entries (extract ALL)
      const fmlDepRe = /Mod ID:\s*'([^']+)',\s*Requested by:\s*'([^']+)'(?:,\s*Expected range:\s*'([^']*)')?(?:,\s*Actual version:\s*'([^']*)')?/gi;
      let fmlMatch;
      while ((fmlMatch = fmlDepRe.exec(blob)) !== null) {
        addLogDep(fmlMatch[2], fmlMatch[1], fmlMatch[3] || "", fmlMatch[4] || "");
      }

      // 6b. Forge / NeoForge prose format: "Mod ponder requires flywheel 1.0.0 or above..." + "Currently, flywheel is not installed"
      const forgeProseDepRe = /\bMod\s+(?!')(?!loading\b)([A-Za-z0-9_-]+)\s+requires\s+([A-Za-z0-9_-]+)(?:\s+([^\r\n]+))?/gi;
      let forgeProseMatch;
      while ((forgeProseMatch = forgeProseDepRe.exec(blob)) !== null) {
        addLogDep(forgeProseMatch[1], forgeProseMatch[2], forgeProseMatch[3] || "");
      }

      // 6c. Fabric / Quilt: "Mod 'Iris' (iris) 1.7.0 requires version ... of mod 'Sodium' (sodium), which is missing!"
      const modReqRe = /Mod\s+'([^']+)'\s+\(([A-Za-z0-9_-]+)\)(?:\s+[^\r\n]{1,40}?)?\s+(?:requires|needs)\s+([^\r\n]+)/gi;
      let modReqMatch;
      while ((modReqMatch = modReqRe.exec(blob)) !== null) {
        const rawTarget = String(modReqMatch[3]);
        const namedModMatch = /mod\s+'[^']+'\s+\(([A-Za-z0-9_-]+)\)/i.exec(rawTarget);
        const parenModMatch = !namedModMatch ? /\(([A-Za-z0-9_-]+)\)/.exec(rawTarget) : null;
        const quotedModMatch = (!namedModMatch && !parenModMatch) ? /'([A-Za-z0-9_-]+)'/.exec(rawTarget) : null;
        const extractedDep = namedModMatch ? namedModMatch[1]
          : (parenModMatch ? parenModMatch[1]
            : (quotedModMatch ? quotedModMatch[1]
              : rawTarget.replace(/\{|\}|version.*|or later.*|any version.*/gi, "").trim().split(/\s+/)[0]));
        const range = /^version ([\d.]+)( or later)? of /i.exec(rawTarget);
        addLogDep(modReqMatch[2], extractedDep, range ? (range[2] ? ">=" : "") + range[1] : "");
      }

      // 6d. Legacy Fabric "Could not find required mod: <src> requires <dep>"
      const fabricDepRe = /Could not find required mod:\s*([A-Za-z0-9_-]+)\s+requires\s+([^\r\n]+)/gi;
      let fabricDepMatch;
      while ((fabricDepMatch = fabricDepRe.exec(blob)) !== null) {
        addLogDep(fabricDepMatch[1], fabricDepMatch[2].replace(/\{|\}|@.*$/g, ""), "");
      }

      // 6e. Fabric / Quilt solution bullets: "- Install <dep>, ..." fallback
      if (/Incompatible mods found!|Incompatible mod set!/i.test(blob)) {
        const installHintRe = /^\s*-\s+Install\s+([A-Za-z0-9_-]+)(?:,\s*([^\r\n]+))?/gim;
        let hintMatch;
        while ((hintMatch = installHintRe.exec(blob)) !== null) {
          const depId = cleanId(hintMatch[1]);
          if (depId && !logDepPairs.some(p => p.depId === depId)) {
            const version = /^version ([\d.]+?)( or later)?\.?$/i.exec((hintMatch[2] || "").trim());
            addLogDep("mod", depId, version ? (version[2] ? ">=" : "") + version[1] : "");
          }
        }
      }

      for (let dIdx = 0; dIdx < logDepPairs.length; dIdx++) {
        const pair = logDepPairs[dIdx];
        const depId = pair.depId;
        const srcId = pair.srcId;
        if (!depId || SYSTEM_IDS[depId] || SYSTEM_IDS[srcId]) continue;

        const srcMod = matchMod(srcId, modIndex);
        if (incompatibleModIds[srcId] || (srcMod && incompatibleFiles[srcMod.fileName])) continue;

        const srcLabel = srcMod ? srcMod.name : (srcId || "mod");
        queueMissingDependency(srcLabel, srcMod ? srcMod.fileName : "", srcMod ? srcMod.id : srcId, depId, pair.range || "", pair.actual || "");
      }
      flushMissingDependencies();
    }

    // 7. Duplicate Mods (from log OR proactive modId -> .jar scan)
    const dupModIds = Object.keys(modIdFileMap).filter(k => modIdFileMap[k].length > 1);
    const dupLogMatch = /DuplicateModsFoundException|Found duplicate mods|Found a duplicate mod\s+([A-Za-z0-9_-]+)|Duplicate mods? found/i.exec(blob);
    if (dupModIds.length > 0) {
      for (let dIdx = 0; dIdx < dupModIds.length; dIdx++) {
        const dupId = dupModIds[dIdx];
        const copies = modIdFileMap[dupId].slice();
        const fixes = [];
        for (let d = 1; d < copies.length && fixes.length < 2; d++) {
          fixes.push({
            id: "disable:" + copies[d].fileName,
            kind: "disable_mod",
            modFileName: copies[d].fileName,
            modName: copies[d].fileName,
            style: fixes.length === 0 ? "primary" : "sub",
            labelKey: "fix_disable_mod",
            labelArgs: [copies[d].fileName]
          });
        }
        if (fixes.length < 2) fixes.push({ id: "open_mods:dup:" + dupId, kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
        const jarList = dupId + " -> " + copies.map(c => c.fileName).join(", ");
        pushCause({ ruleId: "duplicate_mod:" + dupId, titleKey: "r_mod_dup_t", titleArgs: [jarList], descKey: "r_mod_dup_d", descArgs: [], fixes: fixes.slice(0, 2) });
      }
    } else if (dupLogMatch) {
      const logDupIdMatch = dupLogMatch[1] ? null : /Duplicate mod(?:s)?(?:\s+found)?[^\r\n]*?\b([A-Za-z0-9_-]+)\b/i.exec(blob);
      const dupLabel = dupLogMatch[1] || (logDupIdMatch && !SYSTEM_IDS[cleanId(logDupIdMatch[1])] ? logDupIdMatch[1] : "mod");
      pushCause({ ruleId: "duplicate_mod", titleKey: "r_mod_dup_t", titleArgs: [dupLabel], descKey: "r_mod_dup_d", descArgs: [], fixes: [{ id: "open_mods:dup", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] }] });
    }

    // 8. Corrupted Config (NightConfig / TOML)
    const cfgMatch = /Failed loading config file ([^\r\n]+?) of type [^\r\n]+? for modid ([A-Za-z0-9_-]+)/i.exec(blob)
      || /Failed to parse config(?:uration)?(?: file)?\s+([^\r\n]+\.toml)/i.exec(blob);
    const nightCfgMatch = !cfgMatch && (/com\.electronwill\.nightconfig\.core\.io\.ParsingException|ConfigLoadingException|ParsingException:\s*Not enough data available/i.test(blob));
    if (cfgMatch || nightCfgMatch) {
      const rawCfg = cfgMatch ? cfgMatch[1].trim() : "config";
      const cfgModId = (cfgMatch && cfgMatch[2]) ? cfgMatch[2].trim() : "";
      const mod = cfgModId ? matchMod(cfgModId, modIndex) : null;
      const fixes = [];
      if (cfgMatch && isSafeConfigRef(rawCfg)) {
        fixes.push({ id: "backup_cfg:" + rawCfg, kind: "backup_config", configRef: rawCfg, style: "primary", labelKey: "fix_backup_config", labelArgs: [rawCfg.replace(/^.*[\\\/]/, "")] });
      }
      if (mod) {
        fixes.push({ id: "disable:" + mod.fileName, kind: "disable_mod", modFileName: mod.fileName, modName: mod.name, style: "sub", labelKey: "fix_disable_mod", labelArgs: [mod.name] });
      }
      if (fixes.length < 2) fixes.push({ id: "open_cfg", kind: "open_config", style: "sub", labelKey: "btn_open_config", labelArgs: [] });
      pushCause({ ruleId: "mod_config_corrupt", titleKey: "r_mod_config_t", titleArgs: [rawCfg.replace(/^.*[\\\/]/, "")], descKey: "r_mod_config_d", descArgs: [rawCfg], fixes: fixes.slice(0, 2) });
    }

    // 9. Mixin / Mod Entrypoint / Stacktrace Suspects
    const hasHardMixinFailure = /MixinApplyError|InvalidMixinException|MixinTransformerError|Critical injection failure/i.test(blob);
    const hasSpecificModCause = causes.some(c =>
      c.ruleId.indexOf("single_mod_") === 0 ||
      c.ruleId.indexOf("mod_missing_dep") === 0 ||
      c.ruleId.indexOf("mod_conflict") === 0
    );
    const isMixinOrModCrash = hasHardMixinFailure || /LoaderExceptionModCrash|Could not execute entrypoint|ModLoadingException|Failed to create mod instance/i.test(blob);
    const stackSuspects = extractStackSuspects(blob, modIndex);
    if ((isMixinOrModCrash || (causes.length === 0 && stackSuspects.length > 0)) &&
      (!hasSpecificModCause || hasHardMixinFailure) &&
      !addedCauseIds["optifine_conflict"] &&
      !addedCauseIds["mod_conflict"] &&
      !addedCauseIds["modpack_mismatch"]) {
      const suspectText = stackSuspects.length > 0 ? stackSuspects.slice(0, 2).map(m => m.name).join(", ") : "Mod / Mixin";
      const fixes = [];
      for (let i = 0; i < Math.min(stackSuspects.length, 2); i++) {
        const sMod = stackSuspects[i];
        fixes.push({ id: "disable:" + sMod.fileName, kind: "disable_mod", modFileName: sMod.fileName, modName: sMod.name, style: i === 0 ? "primary" : "sub", labelKey: "fix_disable_mod", labelArgs: [sMod.name] });
      }
      if (fixes.length < 2) fixes.push({ id: "open_mods:mixin", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
      pushCause({ ruleId: "mixin_mod_crash", titleKey: "r_mod_mixin_t", titleArgs: [suspectText], descKey: "r_mod_mixin_d", descArgs: [], fixes: fixes.slice(0, 2) });
    }

    // 10. OpenGL / GLFW / Native GPU / Overlay crash
    if (/GLFW error 65542|WGL:\s*The driver does not appear to support OpenGL|Pixel format not accelerated|Couldn't set pixel format|Failed to initialize OpenGL|1282:\s*Invalid operation|RivaTuner Statistics Server|EXCEPTION_ACCESS_VIOLATION[\s\S]{0,400}\[(?:ig|atio|nvoglv)/i.test(blob) ||
      exitCode === -1073740791) {
      const shaderMod = enabledMods.find(m => /iris|oculus|optifine/i.test(m.id + " " + m.fileName));
      const fixes = [];
      if (shaderMod) {
        fixes.push({ id: "disable:" + shaderMod.fileName, kind: "disable_mod", modFileName: shaderMod.fileName, modName: shaderMod.name, style: "primary", labelKey: "fix_disable_mod", labelArgs: [shaderMod.name] });
      }
      fixes.push({ id: "open_logs:gl", kind: "open_logs", style: fixes.length === 0 ? "primary" : "sub", labelKey: "btn_open_logs", labelArgs: [] });
      pushCause({ ruleId: "gl_driver", titleKey: "r_gl_driver_t", titleArgs: [], descKey: "r_gl_driver_d", descArgs: [], fixes: fixes.slice(0, 2) });
    }

    // 10b. Per-mod static audit issues (placed after log-based crash detectors so explicit crash
    // causes always appear first at the top of the dialog).
    if (audit && !audit.isWholeModpackMismatch && Array.isArray(audit.issues)) {
      const seenFiles = {};
      const MAX_STATIC_AUDIT_CAUSES = 15;
      const causesBeforeAudit = causes.length;
      for (let i = 0; i < audit.issues.length; i++) {
        if (causes.length - causesBeforeAudit >= MAX_STATIC_AUDIT_CAUSES) break;
        const issue = audit.issues[i];
        if (!issue) continue;
        if ((issue.kind === "WrongLoader" || issue.kind === "IncompatibleMinecraftVersion") && !seenFiles[issue.fileName]) {
          seenFiles[issue.fileName] = true;
          const modLabel = issue.modName || issue.fileName;
          const isLoader = issue.kind === "WrongLoader";
          const detected = isLoader
            ? ((issue.detectedLoaders && issue.detectedLoaders.length > 0) ? issue.detectedLoaders.join("/") : "Other")
            : ((issue.expectedMinecraftRanges && issue.expectedMinecraftRanges.length > 0) ? issue.expectedMinecraftRanges.join(" | ") : "Other");
          const expected = isLoader ? inst.loaderType : inst.version;

          const ruleId = (isLoader ? "single_mod_loader:" : "single_mod_ver:") + issue.fileName;
          pushCause({
            ruleId: ruleId,
            titleKey: isLoader ? "r_mod_loader_t" : "r_mod_version_t",
            titleArgs: [modLabel, detected, expected],
            descKey: isLoader ? "r_mod_loader_d" : "r_mod_version_d",
            descArgs: [modLabel, detected, expected],
            fixes: [
              {
                id: "reinstall:" + issue.fileName,
                causeRuleId: ruleId,
                kind: "reinstall_mod",
                modFileName: issue.fileName,
                modId: issue.modId || "",
                modName: modLabel,
                style: "primary",
                labelKey: "fix_reinstall_mod",
                labelArgs: [inst.version, inst.loaderType]
              },
              {
                id: "disable:" + issue.fileName,
                causeRuleId: ruleId,
                kind: "disable_mod",
                modFileName: issue.fileName,
                modName: modLabel,
                style: "sub",
                labelKey: "fix_disable_mod",
                labelArgs: [modLabel]
              }
            ]
          });
        } else if ((issue.kind === "MissingDependency" || issue.kind === "BrokenDependencyConstraint") &&
          issue.requiredModId &&
          !SYSTEM_IDS[cleanId(issue.requiredModId)] &&
          !incompatibleFiles[issue.fileName] &&
          !incompatibleModIds[cleanId(issue.modId)]) {
          const modLabel = issue.modName || issue.fileName;
          queueMissingDependency(modLabel, issue.fileName, issue.modId || "", issue.requiredModId, issue.requiredVersionRange || "", "");
        } else if (issue.kind === "IncompatibleModConflict" && issue.requiredModId && !SYSTEM_IDS[cleanId(issue.requiredModId)]) {
          const conflictMod = (issue.conflictingFileName && enabledMods.find(m => m.fileName === issue.conflictingFileName))
            || matchMod(issue.requiredModId, modIndex);
          const fixes = [];
          if (conflictMod) {
            fixes.push({ id: "disable:" + conflictMod.fileName, kind: "disable_mod", modFileName: conflictMod.fileName, modName: conflictMod.name, style: "primary", labelKey: "fix_disable_mod", labelArgs: [conflictMod.name] });
          }
          fixes.push({ id: "disable:" + issue.fileName, kind: "disable_mod", modFileName: issue.fileName, modName: issue.modName || issue.fileName, style: conflictMod ? "sub" : "primary", labelKey: "fix_disable_mod", labelArgs: [issue.modName || issue.fileName] });
          pushCause({
            ruleId: "mod_conflict:" + issue.fileName + ":" + cleanId(issue.requiredModId),
            titleKey: "r_mod_conflict_t",
            titleArgs: [issue.modName || issue.fileName, conflictMod ? conflictMod.name : issue.requiredModId],
            descKey: "r_mod_conflict_d",
            descArgs: [],
            fixes: fixes
          });
        }
      }
      flushMissingDependencies();
    }

    // 11. Generic fallback
    if (causes.length === 0 && (exitCode !== 0 || /FATAL|Exception/i.test(blob))) {
      const fallbackFixes = [];
      if (crashPath) fallbackFixes.push({ id: "open_crash:fb", kind: "open_crash", style: "sub", labelKey: "btn_open_crash", labelArgs: [] });
      fallbackFixes.push({ id: "open_logs:fb", kind: "open_logs", style: "sub", labelKey: "btn_open_logs", labelArgs: [] });
      if (fallbackFixes.length < 2) fallbackFixes.push({ id: "open_mods:fb", kind: "open_mods", style: "sub", labelKey: "btn_open_mods", labelArgs: [] });
      pushCause({ ruleId: "unknown_crash", titleKey: "r_unknown_t", titleArgs: [exitCode], descKey: "r_unknown_d", descArgs: [], fixes: fallbackFixes.slice(0, 2) });
    }

    if (hasJavaIssue) {
      refreshJavaCandidatesAsync(report);
    }

    return causes;
  }

  function parseJavaMajorFromLog(blob) {
    if (!blob) return null;
    const text = String(blob);
    const patterns = [
      /Java Version:\s*(?:1\.)?(\d{1,2})\b/i,
      /Running (?:with )?Java\s+(?:version\s+)?(?:1\.)?(\d{1,2})\b/i,
      /\bjava\.version["'\s:=]+(?:1\.)?(\d{1,2})\b/i,
      /OpenJDK Runtime Environment[^\r\n]*?\b(?:1\.)?(\d{1,2})\.\d+/i
    ];
    for (let i = 0; i < patterns.length; i++) {
      const m = patterns[i].exec(text);
      if (m && m[1]) {
        const major = parseInt(m[1], 10);
        if (major >= 8 && major <= 25) return major;
      }
    }
    return null;
  }

  function inferConfiguredJavaMajor(instSettings) {
    if (!instSettings) return null;
    if (typeof instSettings.actualJavaMajor === "number" && instSettings.actualJavaMajor >= 8 && instSettings.actualJavaMajor <= 25) {
      return Math.trunc(instSettings.actualJavaMajor);
    }
    const p = String(instSettings.customJavaPath || "");
    if (!p) return null;
    const m = /(?:jdk|jre|java|temurin|zulu|corretto|graalvm|adoptium)[-_]?(?:1\.)?(\d{1,2})(?=[._\\\/-]|$)/i.exec(p);
    if (m && m[1]) {
      const major = parseInt(m[1], 10);
      if (major >= 8 && major <= 25) return major;
    }
    return null;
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
    const instSettings = api.instances.getSettings(inst.id) || { effectiveRamMb: 4096, systemMemoryMb: 8192 };
    const audit = safeAuditMods(inst.id);

    const report = {
      instanceId: inst.id,
      instanceName: inst.name,
      instancePath: inst.path,
      instanceVersion: inst.version,
      loaderType: inst.loaderType,
      exitCode: exitCode,
      isLiveRunning: Boolean(params.isLiveRunning),
      analyzedAt: new Date().toLocaleTimeString(),
      crashReportPath: crashPath,
      latestLogPath: latestPath,
      jvmErrorLogPath: jvmErrPath,
      audit: audit,
      causes: [],
      keyLines: extractKeyLines(blob),
      rawBlob: blob,
      appliedFixes: [],
      toggledMods: {},
      fixedMods: {},
      installedDeps: {},
      completedModKeys: {},
      javaLabels: [],
      javaMap: {},
      selectedJavaLabel: "",
      actualJavaMajor: parseJavaMajorFromLog(blob) || inferConfiguredJavaMajor(instSettings) || null,
      preferredJavaMajor: api.java.getRecommendedMajor(inst.version),
      bulkPreview: null,
      busy: null,
      busyFixIds: {},
      inlineFeedback: null,
      aiAvailable: false,
      aiMode: false,
      aiLoading: false,
      aiDiagnosis: null,
      aiRunSeq: 0,
      aiCheckedOnce: false
    };

    report.causes = buildCausesFromInputs(report, blob, enabledMods, instSettings);
    return report;
  }

  function reauditReport(report) {
    const inst = api.instances.getById(report.instanceId);
    if (!inst) return;
    if (!report.busyFixIds) report.busyFixIds = {};
    report.instanceVersion = inst.version;
    report.loaderType = inst.loaderType;
    report.audit = safeAuditMods(inst.id);
    const mods = api.instances.getMods(inst.id) || [];
    const enabledMods = mods.filter(m => m && m.isEnabled);
    const instSettings = api.instances.getSettings(inst.id) || { effectiveRamMb: 4096, systemMemoryMb: 8192 };
    report.causes = buildCausesFromInputs(report, report.rawBlob || "", enabledMods, instSettings);
  }

  function recordApplied(report, fixId, text) {
    if (!report.completedFixIds) report.completedFixIds = {};
    if (fixId) report.completedFixIds[fixId] = true;
    if (!report.appliedFixes.some(x => x.id === fixId && x.text === text)) {
      report.appliedFixes.push({ id: fixId, text: text });
    }
    persistReport(report);
    syncAllViews(report);
  }

  function setBusy(report, label, value, indeterminate) {
    report.busy = {
      label: label,
      value: Math.max(0, Math.min(100, Math.round(value || 0))),
      max: 100,
      indeterminate: Boolean(indeterminate)
    };
    syncAllViews(report);
  }

  function clearBusy(report) {
    report.busy = null;
    syncAllViews(report);
  }

  function getFixBusyKey(fix) {
    if (!fix) return "";
    if (fix.id) return String(fix.id);
    return [fix.kind || "", fix.depModId || "", fix.modFileName || "", fix.flag || ""].join(":");
  }

  function isFixBusy(report, fix) {
    if (!report) return false;
    if (report.busy) return true;
    const key = getFixBusyKey(fix);
    return Boolean(key && report.busyFixIds && report.busyFixIds[key]);
  }

  function setFixBusy(report, fix, busy) {
    if (!report) return;
    if (!report.busyFixIds) report.busyFixIds = {};
    const key = getFixBusyKey(fix);
    if (!key) return;
    const currentlyBusy = Boolean(report.busyFixIds[key]);
    if (Boolean(busy) === currentlyBusy) return;
    if (busy) report.busyFixIds[key] = true;
    else delete report.busyFixIds[key];
    syncAllViews(report);
  }

  function clearFixBusySilent(report, fix) {
    if (!report || !report.busyFixIds) return;
    const key = getFixBusyKey(fix);
    if (key) delete report.busyFixIds[key];
  }

  function clearInlineError(report) {
    if (report && report.inlineFeedback) {
      report.inlineFeedback = null;
    }
  }

  function setInlineError(report, causeRuleId, title, text, toastMsg) {
    if (report) {
      report.busy = null;
      report.inlineFeedback = {
        causeRuleId: causeRuleId || "",
        title: String(title || t("err_action_failed_title")),
        text: String(text || "")
      };
      syncAllViews(report);
    }
    api.ui.showToast(toastMsg || text || title, "error");
  }

  function openPreferredCrashFile(report) {
    const inst = api.instances.getById(report.instanceId);
    const rootPath = (inst && inst.path) || report.instancePath;
    if (!rootPath) {
      setInlineError(report, "", t("err_action_failed_title"), t("toast_no_crash_file"), t("toast_no_crash_file"));
      return;
    }

    const candidates = [report.crashReportPath, report.jvmErrorLogPath, report.latestLogPath, api.fs.join(rootPath, "logs", "latest.log")];
    for (let i = 0; i < candidates.length; i++) {
      if (!candidates[i]) continue;
      const rel = toInstanceRelativePath(rootPath, candidates[i]);
      if (!rel) continue;
      try {
        if (api.instances.openFile(report.instanceId, rel)) return;
      } catch (_) {}
    }
    setInlineError(report, "", t("err_action_failed_title"), t("toast_no_crash_file"), t("toast_no_crash_file"));
  }

  async function runReinstallModFix(report, inst, fix) {
    const modName = fix.modName || fix.modFileName;
    clearInlineError(report);
    setFixBusy(report, fix, true);
    try {
      const jarPath = api.fs.join(inst.path, "mods", fix.modFileName);
      const identified = await api.catalog.identifyMod(jarPath);
      const resolvedModIdForInstall = fix.modId || (identified ? identified.modId : undefined);
      const findPayload = {
        instanceId: inst.id,
        replaceFileName: fix.modFileName,
        projectId: identified && identified.found && identified.projectId ? identified.projectId : undefined,
        modId: resolvedModIdForInstall || undefined,
        query: fix.queryHint || modName,
        fileNameHint: fix.modFileName,
        versionRange: fix.versionRange || undefined,
        gameVersion: inst.version,
        loader: inst.loaderType
      };

      let res;
      if (typeof api.catalog.findAndInstallCompatibleMod === "function") {
        res = await api.catalog.findAndInstallCompatibleMod(findPayload);
      } else {
        const compatible = await api.catalog.findCompatibleVersion(findPayload);
        if (!compatible) {
          clearFixBusySilent(report, fix);
          setInlineError(
            report,
            fix.causeRuleId,
            t("err_no_compatible_title", modName),
            t("err_no_compatible_body", modName, inst.version, inst.loaderType),
            t("toast_no_compatible_mod", modName, inst.version, inst.loaderType)
          );
          return false;
        }
        res = await api.catalog.installMod({
          instanceId: inst.id,
          version: compatible,
          replaceFileName: fix.modFileName,
          modId: resolvedModIdForInstall || undefined,
          versionRange: fix.versionRange || undefined
        });
      }

      clearFixBusySilent(report, fix);
      if (!res || !res.success) {
        if (res && res.error && String(res.error).indexOf("No compatible release found") === 0) {
          setInlineError(
            report,
            fix.causeRuleId,
            t("err_no_compatible_title", modName),
            t("err_no_compatible_body", modName, inst.version, inst.loaderType),
            t("toast_no_compatible_mod", modName, inst.version, inst.loaderType)
          );
          return false;
        }
        const errText = t("toast_fix_failed", (res && res.error) || "install failed");
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), errText, errText);
        return false;
      }

      const baseOld = stripDisabledJarSuffix(fix.modFileName);
      report.fixedMods[fix.modFileName] = res.installedFileName || fix.modFileName;
      if (baseOld) report.fixedMods[baseOld] = res.installedFileName || fix.modFileName;
      if (res.installedFileName) {
        report.fixedMods[res.installedFileName] = res.installedFileName;
        const baseNew = stripDisabledJarSuffix(res.installedFileName);
        if (baseNew) report.fixedMods[baseNew] = res.installedFileName;
      }
      markModCompleted(report, fix, res.installedFileName);
      clearInlineError(report);
      reauditReport(report);
      recordApplied(report, fix.id, t("toast_reinstalled_mod", res.installedFileName || modName));
      api.ui.showToast(t("toast_reinstalled_mod", res.installedFileName || modName));
      return true;
    } catch (err) {
      clearFixBusySilent(report, fix);
      const errText = t("toast_fix_failed", err);
      setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), errText, errText);
      return false;
    } finally {
      setFixBusy(report, fix, false);
    }
  }

  async function runInstallDependencyFix(report, inst, fix) {
    const depId = fix.depModId;
    clearInlineError(report);
    setFixBusy(report, fix, true);
    try {
      const requesterFilePath = fix.requesterFileName ? api.fs.join(inst.path, "mods", fix.requesterFileName) : undefined;
      const resolvedModId = isFabricApiSubmodule(depId) ? "fabric-api" : depId;
      const resolvedProjectId = fix.projectId || (resolvedModId === "fabric-api" ? FABRIC_API_MODRINTH_ID : undefined);
      const effectiveRange = resolvedModId === "fabric-api" ? undefined : (fix.versionRange || undefined);
      const queryText = fix.queryHint || resolvedModId;

      let res = null;
      if (typeof api.catalog.findAndInstallCompatibleMod === "function") {
        res = await api.catalog.findAndInstallCompatibleMod({
          instanceId: inst.id,
          projectId: resolvedProjectId,
          modId: resolvedModId,
          query: queryText,
          source: "auto",
          requesterFilePath: requesterFilePath,
          versionRange: effectiveRange,
          gameVersion: inst.version,
          loader: inst.loaderType
        });
      } else {
        const compatible = await api.catalog.findCompatibleVersion({
          projectId: resolvedProjectId,
          modId: resolvedModId,
          query: queryText,
          source: "auto",
          requesterFilePath: requesterFilePath,
          versionRange: effectiveRange,
          gameVersion: inst.version,
          loader: inst.loaderType
        });

        if (!compatible) {
          clearFixBusySilent(report, fix);
          setInlineError(
            report,
            fix.causeRuleId,
            t("err_no_compatible_title", depId),
            t("err_no_compatible_body", depId, inst.version, inst.loaderType),
            t("toast_no_compatible_mod", depId, inst.version, inst.loaderType)
          );
          return false;
        }

        res = await api.catalog.installMod({
          instanceId: inst.id,
          version: compatible,
          modId: resolvedModId,
          versionRange: effectiveRange
        });
      }

      clearFixBusySilent(report, fix);
      if (!res || !res.success) {
        if (res && res.error && String(res.error).indexOf("No compatible release found") === 0) {
          setInlineError(
            report,
            fix.causeRuleId,
            t("err_no_compatible_title", depId),
            t("err_no_compatible_body", depId, inst.version, inst.loaderType),
            t("toast_no_compatible_mod", depId, inst.version, inst.loaderType)
          );
          return false;
        }
        const errText = t("toast_fix_failed", (res && res.error) || "install failed");
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), errText, errText);
        return false;
      }

      if (!report.installedDeps) report.installedDeps = {};
      const installedName = res.installedFileName || depId;
      report.installedDeps[cleanId(depId)] = installedName;
      if (resolvedModId) report.installedDeps[cleanId(resolvedModId)] = installedName;
      markModCompleted(report, fix, installedName);
      clearInlineError(report);
      reauditReport(report);
      recordApplied(report, fix.id, t("toast_installed_dep", installedName));
      api.ui.showToast(t("toast_installed_dep", installedName));
      return true;
    } catch (err) {
      clearFixBusySilent(report, fix);
      const errText = t("toast_fix_failed", err);
      setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), errText, errText);
      return false;
    } finally {
      setFixBusy(report, fix, false);
    }
  }

  async function runBulkUpdatePreview(report, inst, fix) {
    const targetMc = fix.targetMc || inst.version;
    const targetLoader = fix.targetLoader || inst.loaderType;
    try {
      const audit = safeAuditMods(inst.id);
      const issues = (audit && Array.isArray(audit.issues)) ? audit.issues : [];
      const uniqueMap = {};
      const items = [];
      for (let i = 0; i < issues.length; i++) {
        const it = issues[i];
        if (!it || !it.fileName || uniqueMap[it.fileName]) continue;
        if (it.kind === "WrongLoader" || it.kind === "IncompatibleMinecraftVersion") {
          uniqueMap[it.fileName] = true;
          items.push(it);
        }
      }

      if (items.length === 0) {
        api.ui.showToast(t("preview_none"), "warning");
        return;
      }

      clearInlineError(report);

      setBusy(report, t("step_identifying", inst.name), 5, false);
      const paths = items.map(it => api.fs.join(inst.path, "mods", it.fileName));
      const identifiedMap = await api.catalog.identifyMods(paths);
      const willUpdate = [];
      const willDisable = [];

      for (let i = 0; i < items.length; i++) {
        const it = items[i];
        const path = paths[i];
        const pct = 10 + Math.round(((i + 1) / items.length) * 90);
        setBusy(report, t("step_checking_item", it.modName || it.fileName, i + 1, items.length), pct, false);

        const identified = identifiedMap ? identifiedMap[path] : null;
        const ver = await api.catalog.findCompatibleVersion({
          projectId: identified && identified.found && identified.projectId ? identified.projectId : undefined,
          modId: it.modId || (identified ? identified.modId : undefined),
          query: it.modName || it.fileName,
          fileNameHint: it.fileName,
          gameVersion: targetMc,
          loader: targetLoader
        });

        if (ver) {
          willUpdate.push({ fileName: it.fileName, modName: it.modName || it.fileName, version: ver });
        } else {
          willDisable.push({ fileName: it.fileName, modName: it.modName || it.fileName });
        }
      }

      report.bulkPreview = {
        targetMc: targetMc,
        targetLoader: targetLoader,
        willUpdate: willUpdate,
        willDisable: willDisable
      };
      clearBusy(report);
    } catch (err) {
      const errText = t("toast_fix_failed", err);
      setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), errText, errText);
    }
  }

  async function runBulkUpdateExecute(report, inst) {
    const preview = report.bulkPreview;
    if (!preview) return;
    const updates = preview.willUpdate || [];
    const disables = preview.willDisable || [];
    const total = updates.length + disables.length;
    if (total === 0) {
      report.bulkPreview = null;
      syncAllViews(report);
      return;
    }

    clearInlineError(report);
    let updatedCount = 0;
    let disabledCount = 0;
    let step = 0;
    try {
      for (let i = 0; i < updates.length; i++) {
        step++;
        const item = updates[i];
        setBusy(report, t("step_updating_item", item.modName, step, total), Math.round((step / total) * 100), false);
        const res = await api.catalog.installMod({
          instanceId: inst.id,
          version: item.version,
          replaceFileName: item.fileName
        });
        if (res && res.success) {
          updatedCount++;
        }
      }

      for (let j = 0; j < disables.length; j++) {
        step++;
        const dis = disables[j];
        setBusy(report, t("step_disabling_item", dis.modName, step, total), Math.round((step / total) * 100), false);
        const ok = await api.instances.setModEnabled(inst.id, dis.fileName, false);
        if (ok) disabledCount++;
      }

      report.bulkPreview = null;
      clearBusy(report);
      clearInlineError(report);
      reauditReport(report);
      const summaryMsg = t("toast_bulk_done", updatedCount, disabledCount);
      recordApplied(report, "bulk_update:" + preview.targetMc + ":" + preview.targetLoader, summaryMsg);
      api.ui.showToast(summaryMsg);
    } catch (err) {
      const errText = t("toast_fix_failed", err);
      setInlineError(report, "", t("err_action_failed_title"), errText, errText);
    }
  }

  async function runDownloadJavaFix(report, majorVersion) {
    clearInlineError(report);
    try {
      let lastPct = 0;
      setBusy(report, t("step_downloading_java", majorVersion), 5, false);
      const res = await api.java.download(majorVersion, p => {
        const pct = Math.max(5, Math.round(Number(p || 0) * 100));
        if (pct !== lastPct && report.busy) {
          lastPct = pct;
          report.busy.value = pct;
          syncAllViews(report);
        }
      });

      clearBusy(report);
      if (!res || !res.success) {
        const errText = t("toast_fix_failed", (res && res.error) || "Java download failed");
        setInlineError(report, "", t("err_action_failed_title"), errText, errText);
        return;
      }

      clearInlineError(report);
      refreshJavaCandidatesAsync(report);
      const msg = t("toast_downloaded_java", majorVersion, res.javaPath || "");
      recordApplied(report, "download_java:" + majorVersion, msg);
      api.ui.showToast(msg);
    } catch (err) {
      const errText = t("toast_fix_failed", err);
      setInlineError(report, "", t("err_action_failed_title"), errText, errText);
    }
  }

  function applyFix(report, fix, allowDuringBatch) {
    if (!allowDuringBatch && isFixBusy(report, fix)) return Promise.resolve(false);

    const inst = api.instances.getById(report.instanceId);
    if (!inst) {
      setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("no_profile"), t("no_profile"));
      return Promise.resolve(false);
    }

    clearInlineError(report);

    if (fix.kind === "switch_profile_target") {
      return api.instances.updateSettings(inst.id, {
        gameVersion: fix.targetMc,
        loaderType: fix.targetLoader,
        loaderVersion: ""
      }).then(ok => {
        if (ok) {
          reauditReport(report);
          const msg = t("toast_switched_profile", inst.name, fix.targetMc, fix.targetLoader);
          recordApplied(report, fix.id, msg);
          api.ui.showToast(msg);
          return true;
        }
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", "settings rejected"));
        return false;
      }).catch(err => {
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", err));
        return false;
      });
    }

    if (fix.kind === "bulk_update_preview") {
      runBulkUpdatePreview(report, inst, fix);
      return Promise.resolve(false);
    }
    if (fix.kind === "bulk_update_confirm") {
      runBulkUpdateExecute(report, inst);
      return Promise.resolve(true);
    }
    if (fix.kind === "bulk_update_cancel") {
      report.bulkPreview = null;
      syncAllViews(report);
      return Promise.resolve(false);
    }
    if (fix.kind === "reinstall_mod") {
      return runReinstallModFix(report, inst, fix);
    }
    if (fix.kind === "install_dependency") {
      return runInstallDependencyFix(report, inst, fix);
    }
    if (fix.kind === "apply_selected_java") {
      const selected = report.javaMap && report.selectedJavaLabel ? report.javaMap[report.selectedJavaLabel] : null;
      if (!selected || !selected.path) return Promise.resolve(false);
      return api.instances.updateSettings(inst.id, {
        javaMode: "Custom",
        customJavaPath: selected.path
      }).then(ok => {
        if (ok) {
          const msg = t("toast_applied_java", inst.name, selected.path);
          recordApplied(report, "apply_java:" + selected.path, msg);
          api.ui.showToast(msg);
          return true;
        }
        return false;
      }).catch(err => {
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", err));
        return false;
      });
    }
    if (fix.kind === "download_java") {
      return runDownloadJavaFix(report, fix.majorVersion || report.preferredJavaMajor || 21);
    }
    if (fix.kind === "change_java") {
      const targetMajor = Number(fix.majorVersion || report.preferredJavaMajor || 21);
      const candidates = Object.keys(report.javaMap || {}).map(k => report.javaMap[k]).filter(Boolean);
      const localMatch = candidates.find(j => j.majorVersion === targetMajor && j.path);
      if (localMatch) {
        return api.instances.updateSettings(inst.id, {
          javaMode: "Custom",
          customJavaPath: localMatch.path
        }).then(ok => {
          if (ok) {
            const msg = t("toast_applied_java", inst.name, localMatch.path);
            recordApplied(report, fix.id, msg);
            api.ui.showToast(msg);
            return true;
          }
          setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", "settings rejected"));
          return false;
        }).catch(err => {
          setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", err));
          return false;
        });
      }
      return runDownloadJavaFix(report, targetMajor);
    }
    if (fix.kind === "update_loader") {
      const currentLoader = String(inst.loaderType || "Vanilla").trim();
      const targetLoader = String(fix.loader || currentLoader || "").trim();
      const isCurrentModded = currentLoader.toLowerCase() !== "vanilla" && currentLoader.toLowerCase() !== "";
      if (!targetLoader || (targetLoader.toLowerCase() === "vanilla" && isCurrentModded)) {
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", "loader downgrade blocked"));
        return Promise.resolve(false);
      }
      return api.instances.updateSettings(inst.id, {
        loaderType: targetLoader,
        loaderVersion: ""
      }).then(ok => {
        if (ok) {
          reauditReport(report);
          const msg = t("toast_updated_loader", inst.name, targetLoader);
          recordApplied(report, fix.id, msg);
          api.ui.showToast(msg);
          return true;
        }
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", "settings rejected"));
        return false;
      }).catch(err => {
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", err));
        return false;
      });
    }
    if (fix.kind === "set_ram") {
      return api.instances.updateSettings(inst.id, { ramMb: fix.ramMb }).then(ok => {
        if (ok) {
          recordApplied(report, fix.id, t("toast_fix_ram", fix.ramMb, inst.name));
          api.ui.showToast(t("toast_fix_ram", fix.ramMb, inst.name));
          return true;
        }
        return false;
      }).catch(err => {
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", err));
        return false;
      });
    }
    if (fix.kind === "reset_java") {
      return api.instances.updateSettings(inst.id, { resetJavaToRecommended: true }).then(ok => {
        if (ok) {
          recordApplied(report, fix.id, t("toast_fix_java", inst.name));
          api.ui.showToast(t("toast_fix_java", inst.name));
          return true;
        }
        return false;
      }).catch(err => {
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", err));
        return false;
      });
    }
    if (fix.kind === "remove_jvm_flag") {
      return api.instances.updateSettings(inst.id, { removeJvmArgTokens: [fix.flag] }).then(ok => {
        if (ok) {
          recordApplied(report, fix.id, t("toast_fix_jvm", inst.name));
          api.ui.showToast(t("toast_fix_jvm", inst.name));
          return true;
        }
        return false;
      }).catch(err => {
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", err));
        return false;
      });
    }
    if (fix.kind === "clear_jvm_args") {
      return api.instances.updateSettings(inst.id, { clearInstanceJvmArgs: true }).then(ok => {
        if (ok) {
          recordApplied(report, fix.id, t("toast_fix_jvm", inst.name));
          api.ui.showToast(t("toast_fix_jvm", inst.name));
          return true;
        }
        return false;
      }).catch(err => {
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", err));
        return false;
      });
    }
    if (fix.kind === "disable_mod") {
      const currentlyDisabled = Boolean(report.toggledMods[fix.modFileName]);
      const targetEnabled = currentlyDisabled;
      return api.instances.setModEnabled(inst.id, fix.modFileName, targetEnabled).then(ok => {
        if (ok) {
          const baseFile = stripDisabledJarSuffix(fix.modFileName);
          report.toggledMods[fix.modFileName] = !currentlyDisabled;
          if (baseFile) {
            report.toggledMods[baseFile] = !currentlyDisabled;
            report.toggledMods[baseFile + ".disabled"] = !currentlyDisabled;
          }
          if (!currentlyDisabled) {
            markModCompleted(report, fix);
          } else if (report.completedModKeys) {
            delete report.completedModKeys[getFixTargetModKey(fix)];
          }
          const msg = targetEnabled
            ? t("toast_fix_mod_on", fix.modName || fix.modFileName)
            : t("toast_fix_mod_off", fix.modName || fix.modFileName);
          recordApplied(report, fix.id, msg);
          api.ui.showToast(msg);
          return true;
        }
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", "toggle failed"));
        return false;
      }).catch(err => {
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", err));
        return false;
      });
    }
    if (fix.kind === "backup_config") {
      try {
        const target = resolveSafeConfigTarget(inst.path, fix.configRef);
        if (!target) {
          api.instances.openFolder(inst.id, "config");
          return Promise.resolve(false);
        }
        const bak = target + ".bak";
        api.fs.move(target, bak, true);
        const bakName = bak.replace(/^.*[\\\/]/, "");
        recordApplied(report, fix.id, t("toast_fix_config", bakName));
        api.ui.showToast(t("toast_fix_config", bakName));
        return Promise.resolve(true);
      } catch (err) {
        setInlineError(report, fix.causeRuleId, t("err_action_failed_title"), t("toast_fix_failed", err));
        return Promise.resolve(false);
      }
    }
    if (fix.kind === "open_mods") { api.instances.openSettings(inst.id, "Mods"); return Promise.resolve(false); }
    if (fix.kind === "open_settings") { api.instances.openSettings(inst.id, fix.tab || "Settings"); return Promise.resolve(false); }
    if (fix.kind === "open_logs") { api.instances.openSettings(inst.id, "Logs"); return Promise.resolve(false); }
    if (fix.kind === "open_crash") { api.instances.openFolder(inst.id, "crash-reports"); return Promise.resolve(false); }
    if (fix.kind === "open_config") { api.instances.openFolder(inst.id, "config"); }
    return Promise.resolve(false);
  }

  function fixExecutionPriority(kind) {
    if (kind === "disable_mod" || kind === "backup_config" || kind === "remove_jvm_flag" || kind === "clear_jvm_args") return 1;
    if (kind === "install_dependency" || kind === "reinstall_mod") return 2;
    if (kind === "update_loader" || kind === "switch_profile_target") return 3;
    return 4;
  }

  function normalizeModKey(raw) {
    let s = stripDisabledJarSuffix(String(raw || "").trim())
      .replace(/\.jar$/i, "")
      .replace(/[-_](?:v?\d+(?:[._-]\d+)+.*|v?\d+\.\d+.*|mc\d+.*)$/i, "")
      .replace(/[-_](?:fabric|forge|neoforge|quilt)$/i, "");
    return cleanId(s || raw);
  }

  function getFixTargetModKey(fix) {
    if (!fix) return "";
    if (fix.targetModKey) return fix.targetModKey;
    return normalizeModKey(fix.modId || fix.depModId || fix.modFileName || "");
  }

  function markModCompleted(report, fix, installedFileName) {
    if (!report) return;
    if (!report.completedModKeys) report.completedModKeys = {};
    const keys = [
      fix && fix.targetModKey,
      fix && fix.modId ? normalizeModKey(fix.modId) : "",
      fix && fix.depModId ? normalizeModKey(fix.depModId) : "",
      fix && fix.modFileName ? normalizeModKey(fix.modFileName) : "",
      installedFileName ? normalizeModKey(installedFileName) : ""
    ];
    for (let i = 0; i < keys.length; i++) {
      if (keys[i]) report.completedModKeys[keys[i]] = true;
    }
  }

  function isFixCompleted(report, fix) {
    if (!report || !fix) return false;
    if (report.completedFixIds && fix.id && report.completedFixIds[fix.id]) return true;
    const modKey = getFixTargetModKey(fix);
    if (modKey && report.completedModKeys && report.completedModKeys[modKey]) return true;
    const baseFile = fix.modFileName ? stripDisabledJarSuffix(fix.modFileName) : "";
    if (fix.kind === "disable_mod" && report.toggledMods &&
        (report.toggledMods[fix.modFileName] || (baseFile && report.toggledMods[baseFile]))) {
      return true;
    }
    if (fix.kind === "install_dependency" && report.installedDeps && report.installedDeps[cleanId(fix.depModId)]) {
      return true;
    }
    if (fix.kind === "reinstall_mod" && report.fixedMods &&
        (report.fixedMods[fix.modFileName] || (baseFile && report.fixedMods[baseFile]))) {
      return true;
    }
    return false;
  }

  function isAutoActionableFix(report, fix) {
    if (!fix || !fix.kind) return false;
    if (fix.kind === "open_mods" || fix.kind === "open_settings" || fix.kind === "open_logs" ||
        fix.kind === "open_crash" || fix.kind === "open_config" || fix.kind === "bulk_update_preview" ||
        fix.kind === "bulk_update_confirm" || fix.kind === "bulk_update_cancel") {
      return false;
    }
    if (isFixCompleted(report, fix)) return false;
    return true;
  }

  async function runApplyAllFixes(report, fixes) {
    if (!report || !Array.isArray(fixes) || fixes.length === 0 || report.busy) return;
    const ordered = fixes.slice().sort((a, b) => fixExecutionPriority(a.kind) - fixExecutionPriority(b.kind));
    let appliedCount = 0;
    try {
      for (let i = 0; i < ordered.length; i++) {
        const fx = ordered[i];
        if (!isAutoActionableFix(report, fx)) continue;
        report.busy = {
          label: t("step_apply_all", i + 1, ordered.length),
          value: Math.round(((i + 1) / ordered.length) * 100),
          max: 100,
          indeterminate: false
        };
        syncAllViews(report);
        try {
          const ok = await applyFix(report, fx, true);
          if (ok) appliedCount++;
        } catch (_) {}
      }
      if (appliedCount > 0) {
        api.ui.showToast(t("toast_apply_all_done", appliedCount));
      }
    } finally {
      report.busy = null;
      syncAllViews(report);
    }
  }

  function formatStatusLabel(report) {
    if (report && report.isLiveRunning) {
      return t("status_mod_loading_open");
    }
    if (report && report.exitCode === 0) {
      return t("status_mod_loading_error") + " (" + t("badge_exit", 0) + ")";
    }
    return t("badge_exit", report ? report.exitCode : 0);
  }

  function buildSummaryText(report) {
    const lines = [
      report.instanceName + " (" + report.instanceVersion + " " + report.loaderType + ") | " + formatStatusLabel(report),
      ""
    ];
    report.causes.forEach((c, idx) => {
      lines.push((idx + 1) + ". " + formatCauseText(c.titleKey, c.titleArgs));
      lines.push("   " + formatCauseText(c.descKey, c.descArgs));
    });
    if (report.keyLines.length > 0) {
      lines.push("", "--- " + t("card_evidence") + " ---");
      report.keyLines.forEach(l => lines.push(l));
    }
    return lines.join("\n");
  }

  function findModByIdOrFileName(token, mods) {
    const clean = cleanId(token);
    if (!clean || !Array.isArray(mods)) return null;
    for (let i = 0; i < mods.length; i++) {
      const m = mods[i];
      if (!m) continue;
      const baseFile = stripDisabledJarSuffix(cleanId(m.fileName));
      const baseClean = stripDisabledJarSuffix(clean);
      if (cleanId(m.fileName) === clean || baseFile === baseClean || cleanId(m.id) === clean || cleanId(m.name) === clean) {
        return m;
      }
      const stem = cleanId((m.fileName || "").replace(/\.jar(\.disabled)?$/i, ""));
      if (stem === clean || stem === baseClean) return m;
    }
    return null;
  }

  function stripDisabledJarSuffix(name) {
    return String(name || "").replace(/\.disabled$/i, "");
  }

  function aiActionToFix(report, action, index) {
    if (!action || !action.type) return null;
    const mods = api.instances.getMods(report.instanceId) || [];
    const instSettings = api.instances.getSettings(report.instanceId) || { effectiveRamMb: 4096, systemMemoryMb: 8192 };
    const ruleId = "ai_action_" + index;

    if (action.type === "install_mod" && action.modId) {
      return {
        id: "ai_install:" + cleanId(action.modId),
        kind: "install_dependency",
        depModId: action.modId,
        targetModKey: normalizeModKey(action.modId),
        queryHint: String(action.modId),
        versionRange: action.versionRange || "",
        causeRuleId: ruleId,
        title: action.label || t("fix_install_dep", action.modId),
        reason: action.reason || "",
        buttonLabel: action.label || t("fix_install_dep", action.modId)
      };
    }

    if (action.type === "update_mod" && action.modId) {
      const matched = matchMod(action.modId, mods) || findModByIdOrFileName(action.modId, mods);
      if (matched && matched.fileName) {
        const display = matched.name || matched.id || action.modId;
        const baseFile = stripDisabledJarSuffix(matched.fileName);
        return {
          id: "ai_reinstall:" + baseFile,
          kind: "reinstall_mod",
          modId: matched.id || action.modId,
          targetModKey: normalizeModKey(matched.id || action.modId || baseFile),
          modName: display,
          modFileName: matched.fileName,
          queryHint: String(matched.id || display),
          versionRange: action.versionRange || "",
          causeRuleId: ruleId,
          title: action.label || t("fix_update_mod", display),
          reason: action.reason || "",
          buttonLabel: action.label || t("fix_update_mod", display)
        };
      }
      return {
        id: "ai_install:" + cleanId(action.modId),
        kind: "install_dependency",
        depModId: action.modId,
        targetModKey: normalizeModKey(action.modId),
        queryHint: String(action.modId),
        versionRange: action.versionRange || "",
        causeRuleId: ruleId,
        title: action.label || t("fix_update_mod", action.modId),
        reason: action.reason || "",
        buttonLabel: action.label || t("fix_update_mod", action.modId)
      };
    }

    if (action.type === "disable_mod" && action.modId) {
      const matched = matchMod(action.modId, mods) || findModByIdOrFileName(action.modId, mods);
      if (matched && matched.fileName) {
        const display = matched.name || matched.id || action.modId;
        const baseFile = stripDisabledJarSuffix(matched.fileName);
        return {
          id: "ai_disable:" + baseFile,
          kind: "disable_mod",
          modId: matched.id || action.modId,
          targetModKey: normalizeModKey(matched.id || action.modId || baseFile),
          modFileName: matched.fileName,
          modName: display,
          causeRuleId: ruleId,
          title: action.label || t("fix_disable_mod", display),
          reason: action.reason || "",
          buttonLabel: action.label || t("fix_disable_mod", display)
        };
      }
      return {
        id: "ai_open_mods:" + index,
        kind: "open_mods",
        causeRuleId: ruleId,
        title: action.label || t("btn_open_mods"),
        reason: action.reason || "",
        buttonLabel: action.label || t("btn_open_mods")
      };
    }

    if (action.type === "update_loader") {
      const currentLoader = String(report.loaderType || "Vanilla").trim();
      const targetLoader = String(action.loader || currentLoader || "").trim();
      const isCurrentModded = currentLoader.toLowerCase() !== "vanilla" && currentLoader.toLowerCase() !== "";
      if (!targetLoader || (targetLoader.toLowerCase() === "vanilla" && isCurrentModded)) {
        return null;
      }
      return {
        id: "ai_loader:" + targetLoader,
        kind: "update_loader",
        loader: targetLoader,
        minVersion: action.minVersion || "",
        causeRuleId: ruleId,
        title: action.label || t("fix_update_loader", targetLoader),
        reason: action.reason || "",
        buttonLabel: action.label || t("fix_update_loader", targetLoader)
      };
    }

    if (action.type === "change_java" && action.javaMajor) {
      const major = Math.max(8, Math.min(25, Math.trunc(Number(action.javaMajor))));
      return {
        id: "ai_java:" + major,
        kind: "change_java",
        majorVersion: major,
        causeRuleId: ruleId,
        title: action.label || t("fix_use_java", major),
        reason: action.reason || "",
        buttonLabel: action.label || t("fix_use_java", major)
      };
    }

    if (action.type === "change_ram" && action.ramMb) {
      const sysMb = instSettings.systemMemoryMb || 8192;
      const maxSafe = Math.max(2048, sysMb - 1024);
      const clamped = Math.max(512, Math.min(maxSafe, Math.trunc(Number(action.ramMb))));
      return {
        id: "ai_ram:" + clamped,
        kind: "set_ram",
        ramMb: clamped,
        causeRuleId: ruleId,
        title: action.label || t("fix_ram_high", clamped),
        reason: action.reason || "",
        buttonLabel: action.label || t("fix_ram_high", clamped)
      };
    }

    return null;
  }

  function resolveAiFixButtonState(report, fix) {
    let label = fix.buttonLabel;
    let style = "primary";
    let disabled = isFixBusy(report, fix);
    if (isFixCompleted(report, fix)) {
      label = t("fix_done_badge");
      style = "sub";
      disabled = true;
    }
    return { label: label, style: style, disabled: disabled };
  }

  function buildAiPayload(report) {
    const inst = api.instances.getById(report.instanceId) || {};
    const instSettings = api.instances.getSettings(report.instanceId) || {};
    const mods = (api.instances.getMods(report.instanceId) || []).slice(0, 400);
    const enabledMods = mods.filter(m => m && m.isEnabled);
    const dupMap = buildModIdFileMap(enabledMods);
    const dupSummaryParts = [];
    const dupKeys = Object.keys(dupMap);
    for (let i = 0; i < dupKeys.length; i++) {
      const k = dupKeys[i];
      if (dupMap[k].length > 1) {
        dupSummaryParts.push(k + " -> [" + dupMap[k].map(x => x.fileName + (x.version ? "@" + x.version : "")).join(", ") + "]");
      }
    }
    const baseSummary = (report.keyLines || []).slice(0, 4).join(" | ");
    const rawCrashSummary = dupSummaryParts.length > 0
      ? "Duplicates in mods/: " + dupSummaryParts.join("; ") + (baseSummary ? " | " + baseSummary : "")
      : baseSummary;
    const crashSummary = scrubSecretsBeforeAi(rawCrashSummary);
    const raw = scrubSecretsBeforeAi(String(report.rawBlob || ""));
    let logTail = raw;
    if (logTail.length > 9000) {
      logTail = logTail.slice(logTail.length - 9000);
      const firstNl = logTail.indexOf("\n");
      if (firstNl >= 0 && firstNl < logTail.length - 1) {
        logTail = logTail.slice(firstNl + 1);
      }
    }
    return {
      locale: currentLang,
      minecraftVersion: report.instanceVersion || inst.version || "",
      loader: report.loaderType || inst.loaderType || "",
      loaderVersion: inst.loaderVersion || "",
      javaMajor: report.actualJavaMajor || (instSettings && instSettings.actualJavaMajor ? instSettings.actualJavaMajor : null) || null,
      ramMb: instSettings.effectiveRamMb || null,
      exitCode: report.exitCode,
      crashSummary: crashSummary,
      logTail: logTail,
      mods: mods.map(m => ({
        id: m.id || "",
        name: m.name || "",
        version: m.version || "",
        enabled: Boolean(m.isEnabled)
      }))
    };
  }

  function runAiDiagnosisAsync(report) {
    if (!report || !api.ai || typeof api.ai.diagnose !== "function") return;
    const seq = ++aiRunCounter;
    report.aiRunSeq = seq;
    report.aiLoading = true;
    syncAllViews(report);

    Promise.resolve(api.ai.diagnose(buildAiPayload(report)))
      .then(res => {
        const current = reportsByInstance[report.instanceId] || report;
        if (current.aiRunSeq !== seq && report.aiRunSeq !== seq) return;
        current.aiLoading = false;
        if (!res || !res.available) {
          current.aiAvailable = false;
          current.aiMode = false;
          current.aiDiagnosis = null;
          syncAllViews(current);
          return;
        }
        if (res.success && res.diagnosis) {
          current.aiAvailable = true;
          current.aiDiagnosis = res.diagnosis;
          const actions = Array.isArray(res.diagnosis.actions) ? res.diagnosis.actions : [];
          if (actions.some(a => a && a.type === "change_java") && (!current.javaLabels || current.javaLabels.length === 0)) {
            refreshJavaCandidatesAsync(current);
          }
          persistReport(current);
          syncAllViews(current);
          return;
        }
        // Transient AI error while status remains valid: fall back cleanly to offline rules.
        current.aiMode = false;
        syncAllViews(current);
      })
      .catch(() => {
        const current = reportsByInstance[report.instanceId] || report;
        if (current.aiRunSeq !== seq && report.aiRunSeq !== seq) return;
        current.aiLoading = false;
        current.aiAvailable = false;
        current.aiMode = false;
        syncAllViews(current);
      });
  }

  function probeAiAvailabilityAsync(report) {
    if (!report || !api.ai || typeof api.ai.diagnose !== "function") {
      if (report) {
        report.aiAvailable = false;
        report.aiMode = false;
        report.aiLoading = false;
      }
      return Promise.resolve(false);
    }

    const cached = typeof api.ai.getCachedAvailable === "function" ? api.ai.getCachedAvailable() : null;
    if (cached === true) {
      report.aiAvailable = true;
      report.aiMode = true;
      report.aiCheckedOnce = true;
      return Promise.resolve(true);
    }

    if (cached === false) {
      report.aiAvailable = false;
      report.aiMode = false;
      report.aiLoading = false;
      report.aiCheckedOnce = true;
      return Promise.resolve(false);
    }

    if (typeof api.ai.checkStatus !== "function") {
      report.aiAvailable = false;
      report.aiMode = false;
      report.aiLoading = false;
      return Promise.resolve(false);
    }

    const forceRefresh = false;
    let settled = false;
    return new Promise(resolve => {
      let timerId = null;
      function finish(avail) {
        if (settled) return;
        settled = true;
        if (timerId !== null && api.timers && typeof api.timers.clearTimeout === "function") {
          try { api.timers.clearTimeout(timerId); } catch (_) {}
        }
        const live = reportsByInstance[report.instanceId] || report;
        live.aiCheckedOnce = true;
        if (avail) {
          live.aiAvailable = true;
          live.aiMode = true;
        } else {
          live.aiAvailable = false;
          live.aiMode = false;
          live.aiLoading = false;
        }
        resolve(Boolean(avail));
      }

      if (api.timers && typeof api.timers.setTimeout === "function") {
        try {
          timerId = api.timers.setTimeout(() => finish(false), 3000);
        } catch (_) {}
      }

      Promise.resolve(api.ai.checkStatus(forceRefresh))
        .then(avail => finish(Boolean(avail)))
        .catch(() => finish(false));
    });
  }

  function switchAiMode(report, enableAi) {
    if (!report || !report.aiAvailable) return;
    if (Boolean(enableAi) === Boolean(report.aiMode)) return;
    report.aiMode = Boolean(enableAi);
    if (report.aiMode && !report.aiDiagnosis && !report.aiLoading) {
      runAiDiagnosisAsync(report);
      return;
    }
    syncAllViews(report);
  }

  function formatDetectedIssueLines(report) {
    const raw = Array.isArray(report && report.keyLines) ? report.keyLines : [];
    const out = [];
    const seen = {};
    for (let i = 0; i < raw.length; i++) {
      let line = String(raw[i] || "").trim();
      if (!line) continue;
      line = line.replace(/^\[\d{2}:\d{2}:\d{2}(?:\.\d+)?\]\s*(?:\[[^\]]+\]\s*:?\s*)?/, "");
      line = line.replace(/^\[[^\]]+\/(?:ERROR|FATAL|WARN)\]:?\s*/i, "");
      if (!line) continue;
      if (line.length > 150) line = line.slice(0, 147) + "...";
      const key = line.toLowerCase();
      if (seen[key]) continue;
      seen[key] = true;
      out.push(line);
      if (out.length >= 10) break;
    }
    return out;
  }

  function aiPendingSelectionRank(kind) {
    if (kind === "reinstall_mod" || kind === "install_dependency") return 1;
    if (kind === "update_loader") return 2;
    if (kind === "change_java") return 3;
    if (kind === "set_ram") return 4;
    if (kind === "disable_mod") return 5;
    return 6;
  }

  function getPendingFixes(report) {
    if (!report) return [];
    if (report.aiAvailable && report.aiMode) {
      if (!report.aiDiagnosis) return [];
      const rawActions = Array.isArray(report.aiDiagnosis.actions) ? report.aiDiagnosis.actions : [];
      const actionable = rawActions
        .map((act, idx) => aiActionToFix(report, act, idx))
        .filter(fx => Boolean(fx) && isAutoActionableFix(report, fx));

      // Keep at most one priority action per mod (e.g. prefer update_mod over disable_mod for the same modId)
      const byModKey = {};
      actionable.forEach(fx => {
        const key = getFixTargetModKey(fx);
        if (!key) return;
        const prev = byModKey[key];
        if (!prev || aiPendingSelectionRank(fx.kind) < aiPendingSelectionRank(prev.kind)) {
          byModKey[key] = fx;
        }
      });

      const result = [];
      const usedModKeys = {};
      actionable.forEach(fx => {
        const key = getFixTargetModKey(fx);
        if (!key) {
          result.push(fx);
          return;
        }
        if (usedModKeys[key]) return;
        if (byModKey[key] === fx) {
          usedModKeys[key] = true;
          result.push(fx);
        }
      });
      return result;
    }

    const pending = [];
    (report.causes || []).forEach(c => {
      const primaryFix = Array.isArray(c.fixes) && c.fixes.length > 0 ? c.fixes[0] : null;
      if (primaryFix && isAutoActionableFix(report, primaryFix) &&
          !pending.some(p => p.id && p.id === primaryFix.id)) {
        pending.push(primaryFix);
      }
    });
    return pending;
  }

  function buildOfflineCauseCard(report, c, fb) {
    const cardChildren = [
      {
        type: "text",
        text: formatCauseText(c.descKey, c.descArgs),
        muted: true
      }
    ];

    let renderedInline = false;
    if (fb && fb.causeRuleId && fb.causeRuleId === c.ruleId) {
      renderedInline = true;
      cardChildren.push({
        type: "stack",
        spacing: 2,
        children: [
          { type: "text", text: fb.title, tone: "accent" },
          { type: "text", text: fb.text, muted: true }
        ]
      });
    }

    const hasJavaPicker = Boolean(c.isJavaCause && report.javaLabels && report.javaLabels.length > 0);
    if (hasJavaPicker) {
      cardChildren.push({
        type: "select",
        compact: true,
        label: t("label_java_picker"),
        options: report.javaLabels,
        value: report.selectedJavaLabel,
        disabled: Boolean(report.busy),
        onChange: val => { report.selectedJavaLabel = val; }
      });
    }

    const candidateFixes = (c.fixes || []).slice(0, 2);
    if (c.isJavaCause && hasJavaPicker) {
      const preferredMajor = c.requiredJava || report.preferredJavaMajor || 21;
      const hasMatchingJdk = Object.keys(report.javaMap || {}).some(k =>
        report.javaMap[k] && report.javaMap[k].majorVersion === preferredMajor);
      const resetFix = candidateFixes.find(f => f.kind === "reset_java");
      const downloadFix = candidateFixes.find(f => f.kind === "download_java");
      const applySelectedBtn = {
        type: "button",
        text: t("fix_apply_java"),
        compact: true,
        style: "sub",
        disabled: Boolean(report.busy),
        onClick: () => applyFix(report, { kind: "apply_selected_java" })
      };

      const javaButtons = [];
      if (hasMatchingJdk && resetFix) {
        javaButtons.push({
          type: "button",
          text: formatCauseText(resetFix.labelKey, resetFix.labelArgs),
          compact: true,
          style: "primary",
          disabled: Boolean(report.busy),
          onClick: () => applyFix(report, resetFix)
        });
        javaButtons.push(applySelectedBtn);
      } else if (downloadFix) {
        javaButtons.push({
          type: "button",
          text: formatCauseText(downloadFix.labelKey, downloadFix.labelArgs),
          compact: true,
          style: "primary",
          disabled: Boolean(report.busy),
          onClick: () => applyFix(report, downloadFix)
        });
        javaButtons.push(applySelectedBtn);
      }
      if (javaButtons.length > 0) {
        cardChildren.push({ type: "row", spacing: 6, children: javaButtons.slice(0, 2) });
        return {
          renderedInline: renderedInline,
          card: {
            type: "card",
            compact: true,
            title: formatCauseText(c.titleKey, c.titleArgs),
            children: cardChildren
          }
        };
      }
    }

    const fixButtons = candidateFixes.map((fix, idx) => {
      let label = formatCauseText(fix.labelKey, fix.labelArgs);
      let style = idx === 0 ? "primary" : "sub";
      let disabled = isFixBusy(report, fix);
      if (fix.kind === "disable_mod" && report.toggledMods[fix.modFileName]) {
        label = t("fix_enable_mod", fix.modName || fix.modFileName);
        style = "sub";
      } else if (fix.kind === "install_dependency" && report.installedDeps && report.installedDeps[cleanId(fix.depModId)]) {
        label = t("fix_done_badge");
        style = "sub";
        disabled = true;
      } else if (fix.kind === "reinstall_mod" && report.fixedMods && report.fixedMods[fix.modFileName]) {
        label = t("fix_done_badge");
        style = "sub";
        disabled = true;
      } else if (report.completedFixIds && fix.id && report.completedFixIds[fix.id]) {
        label = t("fix_done_badge");
        style = "sub";
        disabled = true;
      }
      return {
        type: "button",
        text: label,
        compact: true,
        style: style,
        disabled: disabled,
        onClick: () => applyFix(report, fix)
      };
    });

    cardChildren.push({ type: "row", spacing: 6, children: fixButtons });
    return {
      renderedInline: renderedInline,
      card: {
        type: "card",
        compact: true,
        title: formatCauseText(c.titleKey, c.titleArgs),
        children: cardChildren
      }
    };
  }

  function isCompactAiLoading(report) {
    return Boolean(report && report.aiAvailable && report.aiMode && report.aiLoading && !report.aiDiagnosis);
  }

  function buildReportBodyBlocks(report) {
    if (isCompactAiLoading(report)) {
      return [
        {
          type: "row",
          wrap: false,
          justify: "between",
          spacing: 28,
          children: [
            { type: "text", text: t("ai_loading"), muted: false },
            { type: "text", text: "" }
          ]
        },
        { type: "progress", value: 0, max: 100, indeterminate: true },
        {
          type: "button",
          text: t("mode_offline"),
          compact: true,
          style: "ghost",
          onClick: () => switchAiMode(report, false)
        }
      ];
    }

    const blocks = [];

    if (report.busy) {
      blocks.push({
        type: "progress",
        label: report.busy.label || "",
        value: report.busy.value || 0,
        max: report.busy.max || 100,
        indeterminate: Boolean(report.busy.indeterminate)
      });
    }

    if (report.bulkPreview) {
      const pv = report.bulkPreview;
      blocks.push({
        type: "card",
        compact: true,
        title: t("preview_title", pv.targetMc, pv.targetLoader),
        children: [
          {
            type: "row",
            wrap: false,
            justify: "between",
            spacing: 8,
            children: [
              { type: "text", text: t("preview_summary", pv.willUpdate.length, pv.willDisable.length), muted: true },
              {
                type: "row",
                wrap: false,
                spacing: 6,
                children: [
                  {
                    type: "button",
                    text: t("fix_bulk_confirm", pv.willUpdate.length, pv.willDisable.length),
                    compact: true,
                    style: "primary",
                    disabled: Boolean(report.busy),
                    onClick: () => applyFix(report, { kind: "bulk_update_confirm" })
                  },
                  {
                    type: "button",
                    text: t("btn_cancel"),
                    compact: true,
                    style: "sub",
                    disabled: Boolean(report.busy),
                    onClick: () => applyFix(report, { kind: "bulk_update_cancel" })
                  }
                ]
              }
            ]
          }
        ]
      });
    }

    const leftColumn = [];
    let inlineRenderedInCard = false;
    const fb = report.inlineFeedback;

    if (report.aiAvailable && report.aiMode && report.aiDiagnosis) {
      const diag = report.aiDiagnosis;
      const rawActions = Array.isArray(diag.actions) ? diag.actions : [];
      const mappedFixes = rawActions.map((act, idx) => aiActionToFix(report, act, idx)).filter(Boolean);
      if (mappedFixes.length === 0) {
        leftColumn.push({
          type: "card",
          compact: true,
          title: t("ai_card_title"),
          children: [{ type: "text", text: diag.summary, muted: false }]
        });
        leftColumn.push({
          type: "card",
          compact: true,
          title: t("card_fixes_title"),
          children: [{ type: "text", text: t("ai_no_actions"), muted: true }]
        });
      } else {
        mappedFixes.forEach(fix => {
          const btnState = resolveAiFixButtonState(report, fix);
          const children = [];
          if (fb && fb.causeRuleId && fb.causeRuleId === fix.causeRuleId) {
            inlineRenderedInCard = true;
            children.push({
              type: "stack",
              spacing: 2,
              children: [
                { type: "text", text: fb.title, tone: "accent" },
                { type: "text", text: fb.text, muted: true }
              ]
            });
          }
          const btnBlock = {
            type: "button",
            text: btnState.label,
            compact: true,
            style: btnState.style,
            disabled: btnState.disabled,
            onClick: () => applyFix(report, fix)
          };
          if (fix.reason) {
            children.push({
              type: "row",
              wrap: false,
              justify: "between",
              spacing: 8,
              children: [
                { type: "text", text: fix.reason, muted: true },
                btnBlock
              ]
            });
          } else {
            children.push({
              type: "row",
              spacing: 6,
              children: [btnBlock]
            });
          }
          leftColumn.push({
            type: "card",
            compact: true,
            title: fix.title,
            children: children
          });
        });
      }
    } else if (report.causes.length === 0) {
      leftColumn.push({
        type: "card",
        compact: true,
        title: t("badge_no_errors"),
        children: [{ type: "text", text: t("no_causes_desc"), muted: true }]
      });
    } else {
      report.causes.forEach(c => {
        const built = buildOfflineCauseCard(report, c, fb);
        if (built.renderedInline) inlineRenderedInCard = true;
        leftColumn.push(built.card);
      });
    }

    if (fb && !inlineRenderedInCard) {
      leftColumn.unshift({
        type: "card",
        compact: true,
        title: fb.title,
        children: [{ type: "text", text: fb.text, muted: true }]
      });
    }

    if (report.aiNeedsConsent && !report.aiAvailable) {
      leftColumn.unshift({
        type: "card",
        compact: true,
        title: t("ai_consent_title"),
        children: [
          { type: "text", text: t("ai_consent_desc"), muted: true },
          {
            type: "row",
            spacing: 6,
            children: [
              {
                type: "button",
                text: t("ai_consent_enable"),
                compact: true,
                style: "primary",
                disabled: Boolean(report.busy),
                onClick: () => {
                  report.aiNeedsConsent = false;
                  if (api.ai && typeof api.ai.setConsent === "function") {
                    try { api.ai.setConsent(true); } catch (_) {}
                  }
                  syncAllViews(report);
                  probeAiAvailabilityAsync(report).then(avail => {
                    const live = reportsByInstance[report.instanceId] || report;
                    if (avail) {
                      live.aiAvailable = true;
                      live.aiMode = true;
                      runAiDiagnosisAsync(live);
                    }
                    syncAllViews(live);
                  });
                }
              },
              {
                type: "button",
                text: t("ai_consent_decline"),
                compact: true,
                style: "sub",
                disabled: Boolean(report.busy),
                onClick: () => {
                  report.aiNeedsConsent = false;
                  if (api.ai && typeof api.ai.setConsent === "function") {
                    try { api.ai.setConsent(false); } catch (_) {}
                  }
                  syncAllViews(report);
                }
              }
            ]
          }
        ]
      });
    }

    const kvEntries = [
      { key: t("kv_profile"), value: report.instanceName || "-", tone: "neutral" },
      { key: t("kv_version"), value: [report.instanceVersion, report.loaderType].filter(Boolean).join(" ") || "-", tone: "accent" }
    ];
    if (report.audit && report.audit.totalEnabledMods > 0) {
      kvEntries.push({
        key: t("kv_mods"),
        value: t("kv_mods_summary", report.audit.compatibleModsCount, report.audit.incompatibleModsCount, report.audit.totalEnabledMods),
        tone: "neutral"
      });
      if (report.audit.isWholeModpackMismatch && (report.audit.dominantMinecraftVersion || report.audit.dominantLoader)) {
        kvEntries.push({
          key: t("kv_target_detected"),
          value: [report.audit.dominantMinecraftVersion, report.audit.dominantLoader].filter(Boolean).join(" "),
          tone: "accent"
        });
      }
    }
    kvEntries.push({
      key: t("kv_issue"),
      value: report.isLiveRunning ? t("status_mod_loading_error") : t("badge_exit", report.exitCode),
      tone: "neutral"
    });

    const rightColumn = [
      { type: "kv", compact: true, borderless: true, entries: kvEntries }
    ];

    blocks.push({
      type: "columns",
      fill: true,
      columnWidths: "1.35*,0.95*",
      spacing: 12,
      children: [
        { type: "scroll", spacing: 8, compact: true, children: leftColumn },
        { type: "stack", spacing: 8, compact: true, children: rightColumn }
      ]
    });

    return blocks;
  }

  function buildModalActions(report) {
    if (isCompactAiLoading(report)) {
      return [];
    }

    const inst = api.instances.getById(report.instanceId);
    const rootPath = (inst && inst.path) || report.instancePath;
    const hasCrashFile = Boolean(
      (report.crashReportPath && toInstanceRelativePath(rootPath, report.crashReportPath)) ||
      (report.jvmErrorLogPath && toInstanceRelativePath(rootPath, report.jvmErrorLogPath)) ||
      (report.latestLogPath && toInstanceRelativePath(rootPath, report.latestLogPath)) ||
      (rootPath && api.fs.exists(api.fs.join(rootPath, "logs", "latest.log")))
    );
    const busy = Boolean(report.busy);
    const pendingFixes = getPendingFixes(report);
    const hasPendingFixes = pendingFixes.length >= 1;
    const actions = [];

    if (report.aiAvailable) {
      actions.push({
        id: "mode_ai",
        text: t("mode_ai"),
        style: report.aiMode ? "primary" : "sub",
        align: "left",
        disabled: busy,
        closesModal: false,
        onClick: () => switchAiMode(report, true)
      });
      actions.push({
        id: "mode_offline",
        text: t("mode_offline"),
        style: !report.aiMode ? "primary" : "sub",
        align: "left",
        disabled: busy,
        closesModal: false,
        onClick: () => switchAiMode(report, false)
      });
    }

    if (hasPendingFixes) {
      actions.push({
        id: "fix_all",
        text: t("btn_fix_all"),
        style: "primary",
        align: "right",
        disabled: busy,
        closesModal: false,
        onClick: () => runApplyAllFixes(report, pendingFixes)
      });
    }

    if (hasCrashFile) {
      actions.push({
        id: "open_report",
        text: t("btn_open_crash_file"),
        style: "sub",
        align: "right",
        disabled: false,
        closesModal: false,
        onClick: () => openPreferredCrashFile(report)
      });
    }

    actions.push({
      id: "relaunch",
      text: t("btn_launch_again"),
      style: hasPendingFixes ? "sub" : "primary",
      align: "right",
      disabled: busy,
      closesModal: true,
      onClick: () => {
        const liveSession = activeSessions[report.instanceId];
        const currentInst = api.instances.getById(report.instanceId);
        const running = Boolean(liveSession || (currentInst && currentInst.isRunning) || report.isLiveRunning);
        if (running) {
          if (liveSession) liveSession.suppressedByRelaunch = true;
          suppressRelaunchUntil[report.instanceId] = Date.now() + 8000;
          try {
            if (api.launch.kill) api.launch.kill(report.instanceId);
          } catch (_) {}
          if (api.timers && api.timers.setTimeout) {
            api.timers.setTimeout(() => {
              try { api.launch.start(report.instanceId); } catch (_) {}
            }, 650);
          } else {
            api.launch.start(report.instanceId);
          }
        } else {
          api.launch.start(report.instanceId);
        }
      }
    });

    actions.push({
      id: "close",
      text: t("btn_close"),
      style: "sub",
      align: "right",
      closesModal: true
    });

    return actions;
  }

  function formatModalTitle(report) {
    return "";
  }

  function formatModalSubtitle(report) {
    return "";
  }

  function showCrashModalInternal(report) {
    if (!report) return;
    if (activeModal) {
      try { activeModal.close("replaced"); } catch (_) {}
      activeModal = null;
      activeModalInstanceId = null;
    }

    if (report.aiAvailable && report.aiMode && !report.aiDiagnosis && !report.aiLoading) {
      runAiDiagnosisAsync(report);
    }

    const compactLoading = isCompactAiLoading(report);
    const modal = api.ui.showModal({
      title: formatModalTitle(report),
      subtitle: formatModalSubtitle(report),
      width: compactLoading ? 350 : 820,
      maxHeight: 560,
      disableOuterScroll: true,
      showCloseButton: compactLoading,
      closeOnBackdrop: true,
      closeOnEscape: true,
      blocks: buildReportBodyBlocks(report),
      actions: buildModalActions(report)
    });

    activeModal = modal;
    activeModalInstanceId = report.instanceId;
    modal.result.then(() => {
      if (activeModal === modal) {
        activeModal = null;
        activeModalInstanceId = null;
      }
    }).catch(() => {
      if (activeModal === modal) {
        activeModal = null;
        activeModalInstanceId = null;
      }
    });
  }

  function openCrashModal(report) {
    if (!report) return Promise.resolve();
    if (!api.ai || typeof api.ai.diagnose !== "function") {
      report.aiAvailable = false;
      report.aiMode = false;
      report.aiLoading = false;
      showCrashModalInternal(report);
      return Promise.resolve();
    }

    if (typeof api.ai.getConsent === "function") {
      const consent = api.ai.getConsent();
      if (consent && !consent.enabled) {
        report.aiAvailable = false;
        report.aiMode = false;
        report.aiLoading = false;
        report.aiNeedsConsent = !consent.asked;
        showCrashModalInternal(report);
        return Promise.resolve();
      }
      report.aiNeedsConsent = false;
    }

    const cached = typeof api.ai.getCachedAvailable === "function" ? api.ai.getCachedAvailable() : null;
    if (cached === true) {
      report.aiAvailable = true;
      report.aiMode = true;
      report.aiCheckedOnce = true;
      showCrashModalInternal(report);
      return Promise.resolve();
    }

    return probeAiAvailabilityAsync(report).then(() => {
      const live = reportsByInstance[report.instanceId] || report;
      showCrashModalInternal(live);
    });
  }

  function syncAllViews(report) {
    if (report && activeModal && activeModalInstanceId === report.instanceId) {
      try {
        const compactLoading = isCompactAiLoading(report);
        activeModal.update({
          title: formatModalTitle(report),
          subtitle: formatModalSubtitle(report),
          width: compactLoading ? 350 : 820,
          maxHeight: 560,
          canClose: compactLoading,
          blocks: buildReportBodyBlocks(report),
          actions: buildModalActions(report)
        });
      } catch (_) {}
    }
  }

  function persistReport(report) {
    if (!api.config.get("saveHistory", true) || !report) return;
    try {
      const p = api.fs.join(api.fs.dataDir(), "report-" + report.instanceId + ".json");
      const snapshot = Object.assign({}, report, {
        rawBlob: undefined,
        javaMap: undefined,
        busy: null,
        busyFixIds: undefined,
        inlineFeedback: null,
        aiLoading: false
      });
      api.fs.writeText(p, JSON.stringify(snapshot, null, 2));
    } catch (e) {
      api.log.warn("Crash Doctor save skipped: " + e);
    }
  }

  function createSession(instance) {
    return {
      instanceId: instance.id,
      instance: instance,
      launchSessionId: instance.launchSessionId || "",
      ringLines: new Array(SESSION_RING_CAPACITY),
      ringIndex: 0,
      ringCount: 0,
      fatalDetected: false,
      modalShownLive: false,
      suppressedByRelaunch: false,
      detectedCrashReportPath: null,
      initialCrashFiles: snapshotCrashFiles(instance.path),
      liveTimerId: null
    };
  }

  function pushSessionLine(session, line) {
    session.ringLines[session.ringIndex] = line;
    session.ringIndex = (session.ringIndex + 1) % SESSION_RING_CAPACITY;
    if (session.ringCount < SESSION_RING_CAPACITY) {
      session.ringCount++;
    }
  }

  function readSessionLines(session) {
    if (!session || !session.ringCount) return [];
    const count = session.ringCount;
    const out = new Array(count);
    const start = count < SESSION_RING_CAPACITY ? 0 : session.ringIndex;
    for (let i = 0; i < count; i++) {
      out[i] = session.ringLines[(start + i) % SESSION_RING_CAPACITY];
    }
    return out;
  }

  function containsLiveCrashPattern(lines) {
    if (!Array.isArray(lines) || lines.length === 0) return false;
    for (let i = 0; i < lines.length; i++) {
      const entry = String(lines[i] || "");
      if (LIVE_CRASH_LOG_REGEX.test(entry)) return true;
    }
    return false;
  }

  function openLiveSessionModal(session) {
    if (!session) return;
    session.liveTimerId = null;
    if (activeSessions[session.instanceId] !== session) return;
    if (session.modalShownLive || session.suppressedByRelaunch) return;

    session.modalShownLive = true;
    const inst = api.instances.getById(session.instanceId) || session.instance;
    const report = analyzeCrash({
      instance: inst,
      exitCode: 0,
      crashReportPath: session.detectedCrashReportPath,
      latestLogPath: session.launchSessionId ? null : api.fs.join(inst.path, "logs", "latest.log"),
      jvmErrorLogPath: null,
      tailLogs: readSessionLines(session),
      isLiveRunning: true
    });

    reportsByInstance[inst.id] = report;
    persistReport(report);

    if (api.config.get("autoModalOnCrash", true)) {
      return openCrashModal(report);
    }
  }

  function refreshLiveModalWithCrashReport(session, savedPath) {
    if (!session || !savedPath) return;
    const existing = reportsByInstance[session.instanceId];
    if (!existing) return;

    const inst = api.instances.getById(session.instanceId) || session.instance;
    const safeSavedPath = resolveSafeCrashReportPath(inst && inst.path, savedPath);
    if (!safeSavedPath) return;
    const refreshed = analyzeCrash({
      instance: inst,
      exitCode: existing.exitCode,
      crashReportPath: safeSavedPath,
      latestLogPath: existing.latestLogPath,
      jvmErrorLogPath: existing.jvmErrorLogPath || null,
      tailLogs: readSessionLines(session),
      isLiveRunning: existing.isLiveRunning
    });
    refreshed.appliedFixes = existing.appliedFixes || [];
    refreshed.toggledMods = existing.toggledMods || {};
    refreshed.fixedMods = existing.fixedMods || {};
    refreshed.installedDeps = existing.installedDeps || {};
    refreshed.completedModKeys = existing.completedModKeys || {};
    refreshed.completedFixIds = existing.completedFixIds || {};
    refreshed.busyFixIds = existing.busyFixIds || {};
    refreshed.busy = existing.busy || null;
    refreshed.selectedJavaLabel = existing.selectedJavaLabel || refreshed.selectedJavaLabel;
    refreshed.aiAvailable = Boolean(existing.aiAvailable);
    refreshed.aiMode = Boolean(existing.aiMode);
    refreshed.aiLoading = Boolean(existing.aiLoading);
    refreshed.aiDiagnosis = existing.aiDiagnosis || null;
    refreshed.aiRunSeq = existing.aiRunSeq || 0;
    refreshed.aiCheckedOnce = Boolean(existing.aiCheckedOnce);
    reportsByInstance[session.instanceId] = refreshed;
    persistReport(refreshed);
    syncAllViews(refreshed);
  }

  api.onGameLaunched((instance) => {
    if (!instance || !instance.id) return;
    delete suppressRelaunchUntil[instance.id];

    const previous = activeSessions[instance.id];
    if (previous && previous.liveTimerId && api.timers && api.timers.clearTimeout) {
      try { api.timers.clearTimeout(previous.liveTimerId); } catch (_) {}
    }

    activeSessions[instance.id] = createSession(instance);
  });

  api.onGameLog((entry) => {
    try {
      if (!entry || !entry.message) return;
      let session = activeSessions[entry.instanceId];
      if (entry.launchSessionId) {
        if (!session || session.launchSessionId !== entry.launchSessionId) return;
      } else {
        // Legacy launch providers do not identify lines. Never guess between games.
        const ids = Object.keys(activeSessions);
        if (ids.length !== 1) return;
        session = activeSessions[ids[0]];
        if (session.launchSessionId) return;
      }
      const rawLine = String(entry.message);
      const line = rawLine.length > 2000 ? rawLine.slice(0, 2000) : rawLine;
      pushSessionLine(session, line);

      if (!session.detectedCrashReportPath && mayContainCrashReportSaved(line)) {
        const savedMatch = CRASH_REPORT_SAVED_REGEX.exec(line);
        if (savedMatch && savedMatch[1]) {
          const liveInst = api.instances.getById(session.instanceId) || session.instance;
          const savedPath = resolveSafeCrashReportPath(liveInst && liveInst.path, String(savedMatch[1]).trim());
          if (savedPath) {
            session.detectedCrashReportPath = savedPath;
            if (session.modalShownLive && activeModal && activeModalInstanceId === session.instanceId) {
              if (api.timers && api.timers.setTimeout) {
                api.timers.setTimeout(() => {
                  if (activeSessions[session.instanceId] === session && activeModal && activeModalInstanceId === session.instanceId) {
                    refreshLiveModalWithCrashReport(session, savedPath);
                  }
                }, 500);
              } else {
                refreshLiveModalWithCrashReport(session, savedPath);
              }
            }
          }
        }
      }

      if (mayContainLiveCrashSignal(line) && LIVE_CRASH_LOG_REGEX.test(line)) {
        session.fatalDetected = true;
        if (!session.modalShownLive && !session.liveTimerId && !session.suppressedByRelaunch) {
          if (api.timers && api.timers.setTimeout) {
            session.liveTimerId = api.timers.setTimeout(() => openLiveSessionModal(session), 750);
          } else {
            openLiveSessionModal(session);
          }
        }
      }
    } catch (_) {
      // Keep Crash Doctor healthy if a malformed log payload arrives.
    }
  });

  api.onGameExited((instance, exitCode, details) => {
    const d = details || {};
    const session = (instance && instance.id && activeSessions[instance.id]) || null;
    if (session && session.launchSessionId !== (d.launchSessionId || "")) return;
    if (instance && instance.id && session) {
      if (session.liveTimerId && api.timers && api.timers.clearTimeout) {
        try { api.timers.clearTimeout(session.liveTimerId); } catch (_) {}
        session.liveTimerId = null;
      }
      delete activeSessions[instance.id];
    }
    const suppressUntil = instance && instance.id ? suppressRelaunchUntil[instance.id] : 0;
    if (d.userStopped || (session && session.suppressedByRelaunch) || (suppressUntil && Date.now() < suppressUntil && exitCode !== 0)) {
      if (instance && instance.id) delete suppressRelaunchUntil[instance.id];
      return;
    }

    const detectedPath = session ? session.detectedCrashReportPath : null;
    const newSessionCrashPath = (instance && instance.path && session)
      ? findNewCrashFile(instance.path, session.initialCrashFiles)
      : null;
    const sessionLines = session ? readSessionLines(session) : [];
    const latestLogPath = d.latestLogPath || null;
    let hasCrashSignals = exitCode !== 0 ||
      Boolean(d.crashReportPath) ||
      Boolean(d.jvmErrorLogPath) ||
      Boolean(detectedPath) ||
      Boolean(newSessionCrashPath) ||
      Boolean(session && session.fatalDetected) ||
      containsLiveCrashPattern(d.tailLogs) ||
      containsLiveCrashPattern(sessionLines);

    if (!hasCrashSignals && exitCode === 0 && latestLogPath) {
      const latestPreview = safeReadLimited(latestLogPath, 45000);
      if (latestPreview && MOD_LOAD_FAILURE_LOG_REGEX.test(latestPreview)) {
        hasCrashSignals = true;
      }
    }

    if (!hasCrashSignals) return;

    const crashReportPath = d.crashReportPath || detectedPath || newSessionCrashPath || null;
    const mergedTailLogs = (Array.isArray(d.tailLogs) && d.tailLogs.length > 0)
      ? d.tailLogs
      : sessionLines;

    if (session && session.modalShownLive && instance && reportsByInstance[instance.id]) {
      const existing = reportsByInstance[instance.id];
      const latestCrashPath = crashReportPath || existing.crashReportPath;
      const needReanalyze = Boolean(latestCrashPath || latestLogPath || d.jvmErrorLogPath || mergedTailLogs.length);
      const updated = needReanalyze
        ? analyzeCrash({
            instance: instance,
            exitCode: exitCode,
            crashReportPath: latestCrashPath,
            latestLogPath: latestLogPath,
            jvmErrorLogPath: d.jvmErrorLogPath || existing.jvmErrorLogPath || null,
            tailLogs: mergedTailLogs,
            isLiveRunning: false
          })
        : existing;

      if (needReanalyze) {
        updated.appliedFixes = existing.appliedFixes || [];
        updated.toggledMods = existing.toggledMods || {};
        updated.fixedMods = existing.fixedMods || {};
        updated.installedDeps = existing.installedDeps || {};
        updated.completedModKeys = existing.completedModKeys || {};
        updated.completedFixIds = existing.completedFixIds || {};
        updated.selectedJavaLabel = existing.selectedJavaLabel || updated.selectedJavaLabel;
        updated.aiAvailable = Boolean(existing.aiAvailable);
        updated.aiMode = Boolean(existing.aiMode);
        updated.aiLoading = Boolean(existing.aiLoading);
        updated.aiDiagnosis = existing.aiDiagnosis || null;
        updated.aiRunSeq = existing.aiRunSeq || 0;
        updated.aiCheckedOnce = Boolean(existing.aiCheckedOnce);
      } else {
        updated.exitCode = exitCode;
        updated.isLiveRunning = false;
      }

      reportsByInstance[instance.id] = updated;
      persistReport(updated);
      if (activeModal && activeModalInstanceId === instance.id) {
        syncAllViews(updated);
      }
      return;
    }

    const report = analyzeCrash({
      instance: instance,
      exitCode: exitCode,
      crashReportPath: crashReportPath,
      latestLogPath: latestLogPath,
      jvmErrorLogPath: d.jvmErrorLogPath || null,
      tailLogs: mergedTailLogs,
      isLiveRunning: false
    });

    reportsByInstance[instance.id] = report;
    persistReport(report);

    if (api.config.get("autoModalOnCrash", true)) {
      return openCrashModal(report);
    }
  });

  api.onLanguageChanged((lang) => {
    currentLang = normalizeLang(lang);
    if (activeModal && activeModalInstanceId && reportsByInstance[activeModalInstanceId]) {
      syncAllViews(reportsByInstance[activeModalInstanceId]);
    }
  });
}
