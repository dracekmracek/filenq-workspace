# FilenQ Workspace — realizační plán (13. 11. 2026)

## 1. Cíl a hranice projektu

Windows-first desktop aplikace, která zachovává kvalitní lokální správu souborů a přidává integrované administrátorské pracovní prostředí: SFTP/SSH, RDP, terminály PowerShell/CMD/WSL, PostgreSQL/MSSQL, monitoring Windows/Linux, diagnostiku HTTP/TLS/DNS/TCP, bezpečné SSH tunely, síťová připojení a produktivitu (štítky, oblíbené, shelf, historie schránky). Není to webová aplikace ani jen launcher externích nástrojů.

**Výchozí kandidát:** files-community/Files (WinUI 3/C#/.NET). Kandidát musí projít technickými testy; fork není bezpodmínečný závazek. Files má záložky, dual-pane, tags a FTP/FTPS, ale nemá nativní SFTP a otvírá externí terminál. Právě to se musí doplnit. Zásadní je integrace skutečného RDP klienta do okna a bezpečný distribuční build.

**Platforma:** Windows 11 x64 primárně, Windows 10 pouze po cílené kompatibilitní kontrole; vývojový host macOS + Cursor, build GitHub Actions s Windows runnerem, integrační a finální testy na legálně spravovaném Windows test PC.

**Licence:** repo Files deklaruje MIT + MPL-2.0; prověřit konkrétní soubory, zdroje/attribution, třetí strany a ochranné známky. Před vlastní distribucí splnit všechna licenční oznámení a povinnosti ke změněným MPL souborům. Nevyužívat licence nebo kód OpsMaxx/Navop bez auditu podmínek. Název FilenQ Workspace je pracovní.

## 2. Způsob práce

1. Na Macu se vyvíjí v Cursoru, čte dokumentace a píší platformově nezávislé testy.
2. GitHub Actions na Windows sestaví skutečný solution, spustí unit/integration testy, vytvoří artefakt a zveřejní logy. CI build **není** zárukou funkčního UI ani plnohodnotného RDP.
3. Na Windows test PC se po každém milníku spouštějí manuální smoke testy, logy, obrázky, profiler/benchmarky. Nikoli až na konci projektu.
4. Každý milník má vlastní malou větev/PR, reprodukovatelný build, výsledky testů, stručný changelog a rollback.
5. Cursor nesmí prohlašovat testy ani sestavení za proběhlé, pokud neviděl jejich výsledek. Když nemá CI autorizaci, připraví workflow a přesné kroky pro spuštění.
6. Firemní přístupy a data nevkládat do veřejných repozitářů, CI, AI logů ani externích testovacích endpointů. Ověřit pravidla firemního PC.

## 3. Architektura

- **Shell/UI:** převzatý explorer (Files), dockovací workspace, karty modulů, obnovitelné layouty, Command Palette a klávesové zkratky.
- **Core:** `ConnectionProfile`, `HostIdentity`, `CredentialReference`, `WorkspaceLayout`, `IFileProvider`, `IConnectionService`, `IWorkspaceTool`, `IOperation`, `IActivityLog`. Profily sdružují služby jednoho hostu; každá služba má vlastní autentizaci/autorizaci.
- **File System:** lokální a existující FTP/FTPS; nový SFTP provider; SMB/UNC prostřednictvím Windows, později S3/WebDAV. Protokoly bez magických konverzí cest.
- **Connections:** SSH.NET nebo jiná ověřená licence/knihovna; host key pinning/known hosts, agent, klíče, jump hosts, tunely a connection lifecycle.
- **Terminal:** Windows ConPTY + správný VT renderer; PowerShell 7/Windows PowerShell/cmd/WSL; oddělený SSH terminal a možnost startu v aktivní cestě.
- **Database:** Npgsql a Microsoft.Data.SqlClient, rozšiřitelné provider rozhraní, query editor, bezpečné zobrazení/editace, TLS, Integrated Auth a SSH forwarding.
- **Remote Desktop:** technický spike pro nativní Windows RDP ActiveX/HWND embedding; žádné SetParent hacky; fallback samostatné WPF hostované okno nebo zvolená externí RDP komponenta, popsané omezení.
- **Monitoring:** agentless SSH/PowerShell Remoting/WMI/CIM, zjišťování metrik s omezeným pollingem; opt-in agent pouze když prokazatelně potřeba.
- **Tools:** HTTP/REST s kolekcemi, TLS inspektor, DNS, ping, TCP test, hash/checksum, SSH tunnel manager, ovládání schválených VPN klientů bez obcházení politik.
- **Productivity:** tags/favorites/search/smart folders, dočasný Shelf, historie schránky opt-in, historie operací, místní redigované diagnostické logy.
- **Security:** Windows Credential Manager/DPAPI podle typu tajemství, redakce logů, případné přihlášení do firemních zdrojů jen se schválením, timeouty, provoz bez telemetrie jako výchozí.
- **Persistence:** SQLite pro metadata a nastavení; neukládat do DB přihlašovací tajemství v čitelné podobě.

## 4. Prioritizace

| Úroveň | Obsah | Kritérium |
|---|---|---|
| P0: základ | Funkční fork/alternativní shell, CI, nav/split/tabs, registry připojení, SFTP, SSH, terminál, editace textu, PostgreSQL + MSSQL, RDP spike | Skutečný build a reálný Windows test |
| P1: admin | RDP produkční kvality, monitoring, SSH tunnels, transfer queue/sync, SQL transakce/import/export, HTTP/API, SMB, log tail | Stabilní po výpadcích a obnovení spojení |
| P2: produktivita | Smart folders, clipboard history, OCR/PDF utility, Git/Docker, VPN manager, plugin API, extensibilní nástroje | Funkce vyžadují samostatná přijetí a bezpečnostní testy |

## 5. Milníky a brány kvality

### M0 — Repozitář, audit, reprodukovatelný základ
- Zdroj Files připnout na konkrétní commit/tag; zachovat `upstream` a licenční soubory, pročíst `AGENTS.md`/`.editorconfig`.
- Vytvořit soukromý vývojový repozitář způsobem, který zachová upstream historii, nedotkne se původního originu a nevyžaduje automatický push bez povolení.
- Windows GitHub Actions runner: přesné verze toolchainu/SDK, MSBuild/NuGet restore, testy, upload logů a build artefaktu.
- Ověřit skutečně **instalovatelný/spustitelný** výstup. Primárně respektovat existující balení Files. Alternativně prozkoumat unpackaged self-contained build (nepředpokládat, že funguje). MSIX pro instalaci vyžaduje důvěryhodný podpis.
- Dokumentace `docs/architecture`, `docs/licensing`, `docs/decision`, `docs/build`, `docs/roadmap`; report skutečně ověřených vs neověřených tvrzení.
**Brána:** baseline beze změny funkčně sestaven, stažitelný testovací build, Windows smoke test průzkumníka. Pokud nelze, nepokračovat.

### M1 — Workspace a host context
- První vlastní karty/panely, uložení a obnova layoutu, Command Palette, základní navigace mezi moduly.
- Centrální registry serverů, složek a endpointů, bezpečné reference na credentials.
- Zachovat funkce Files (lokální soubory, drag/drop, záložky, tags, vyhledávání, přejmenování, mazání s potvrzením).
**Brána:** opakované otvírání a zavírání 10 karet, restart a obnova rozložení, žádné regressions v průzkumníkovi.

### M2 — SSH/SFTP a souborové přenosy
- SFTP jako skutečný souborový provider: adresářová navigace, listing, metadata, operace, čtení a zápis, dvojpanel lokál↔server.
- SSH klíče, agent, jump host tam kde podporováno, host-key verification, timeouts, disconnection/reconnect.
- Queue, progress, pause/cancel kde to protokol dovolí, kontrolované opakování, dočasný upload + rename, validace kolizí, souborové časy/práva.
- Remote text editing s kontrolou verze (mtime/size/hash/ETag-like), zabezpečené zápisy, diffs.
**Brána:** přenos 1× velký soubor a 1000 malých, test výpadku, overwrite collision, bezpečná editace souboru na testovací VM.

### M3 — Terminál
- ConPTY, PowerShell 7, Windows PowerShell 5.1, CMD, WSL podle dostupnosti, SSH shell, ANSI/VT, resize, copy/paste, procesový lifecycle.
- Konfigurovatelné profily, terminál v dolním panelu, několik souběžných relací.
**Brána:** interaktivní příkazy, barevné TUI, UTF-8, resize, exit, reconnect, odpojení bez zombie procesů.

### M4 — PostgreSQL a MSSQL
- SQL clients s oddělenou connection vrstvou, Npgsql/SqlClient, TLS, windows authentication, SSH tunnel, timeout/cancel.
- Object explorer, query editor, tabulkový grid, lazy pages/stream, výsledky, export CSV/JSON, SQL history, transakce, explicitní potvrzení destruktivních akcí.
- SQL syntax highlighting, search, bezpečné editace, ochrana read-only spojení.
**Brána:** integrační test na neprodukční databázi, timeout, výpadek, rollback, 100k řádků bez načtení do UI RAM.

### M5 — RDP a monitoring
- Embedded RDP spike musí projít před plnou implementací; klávesnice, myš, Ctrl+Alt+End, DPI, fullscreen, reconnect, minimální úniky zdrojů.
- Monitoring Windows přes povolené WinRM/CIM a Linux přes SSH; CPU, RAM, disk, sítě, procesy/služby, Docker stav, volitelně logy.
**Brána:** 3 RDP relace a několikanásobné přepínání; monitoring 5+ hostů bez blokování UI a bez nadměrného pollingu.

### M6 — Síťové utility
- HTTP/API klient s request history a collections, TLS cert viewer, TCP/DNS/ping/route, SSH tunnels, connection diagnosis.
- VPN pouze správa/použití existujících podporovaných klientů; žádné obcházení firemní autentizace.
**Brána:** výsledky odpovídají CLI referencím; žádné tajné hlavičky/parametry v nechráněných logách.

### M7 — Produktivita a náhledy
- Favorite locations, tags, Shelf, safe clipboard history, vyhledávání a filtry lokál/SFTP, code & config previews, PDF a images, log tail.
- Později volitelné OCR a pokročilé PDF; každou závislost licenčně ověřit.
**Brána:** preview nemění soubor; clipboard history opt-in, exclusion a retention; test velkých souborů.

### M8 — Hardening, release a správa
- Testy síťových výpadků, update, podpisy, rollback, diagnostické balíčky, dokumentace, bezproblémová odinstalace.
- Benchmarky vůči nezměněnému Files na stejném hardware; procesy bez otevřeného modulů nemají významně zhoršit idle.
- Instalace/test PC jen v souladu s organizací. Rozdíl dev build, test build, release; certifikáty nepatří do repozitáře.
**Brána:** projdou akceptační scénáře; publikovatelné artefakty s dohledatelnou verzí a zdrojovým commitem.

## 6. Testovací scénáře na Windows PC

1. Otevřít dvě lokální složky, 10 000 položek, filtrovat, přejmenovat, drag/drop, obnovit session.
2. Připojit se SFTP klíčem, porovnat složky, přenést 1000 malých souborů, validovat obsah.
3. Přerušit síť během uploadu a prověřit obnovitelnost a integritu.
4. Otevřít vzdálený `docker-compose.yml`, upravit, uložit, potvrdit kolizi změny v mezidobí.
5. Otevřít tři terminály PowerShell/CMD/SSH a bez úniku procesů je zavřít.
6. Připojit PostgreSQL přímo i přes SSH tunel, SELECT, bezpečný UPDATE v test DB, ROLLBACK, export.
7. Připojit MSSQL s podporovanou autentizací, procházet objekty, spustit parametrizované příkazy, zrušit běžící query.
8. Test RDP do vlastní VM, změnit rozlišení, fullscreen, reconnect a ovládání clipboard redirection.
9. Monitorovat Windows a Linux po 30 min, suspend/reconnect a změny sítě.
10. Test HTTP 200/4xx/timeout, DNS, TLS chain, TCP fail a tunely.
11. Vyzkoušet tags/favorites/smart collections, clipboard exclusion a smazání historie.
12. Zavřít app během přenosu a zkontrolovat integritu, frontu a konzistenci obnovené relace.
13. Test bez admin práv, offline, blokovaných portů, AppLocker/WDAC pouze tam, kde je testování autorizováno.
14. Převést logy do diagnostického balíčku bez hesel, tokenů a produkčního obsahu.

## 7. Výkon a benchmark

Neslibovat absolutní paměť nebo startup bez baseline. Měřit cold/warm startup, RSS/working set po 5 a 30 minutách, first-paint, načtení 10k/50k položek, průchod náhledů, přenos SFTP, SQL 100k result (paged), 5 RDP/SSH sessions, idle CPU, ztráty paměti v cyklech otevírání. Vždy referenční hodnoty na stejném PC s nezměněným Files a hardware/OS uvedenými v protokolu.

## 8. Co udělat teď

1. Mac: vytvořit prázdnou vývojovou složku `filenq-workspace` a otevřít ji v Cursoru.
2. Vytvořit **soukromý** GitHub repozitář (nebo autorizovat Cursor, aby ho vytvořil); neklikat automaticky na public fork, pokud chceš soukromý vývoj.
3. Do Cursor Agent vložit `CURSOR_MASTER_PROMPT.md`. Nechat nejprve dokončit M0, nic navíc.
4. Zkontrolovat první GitHub Actions běh. Pokud neuspěje, opravit toolchain/workflow, nikoli maskovat výpadek CI.
5. Stáhnout skutečný Windows test build, s povolením správce PC jej spustit, poskytnout Cursoru logy a přesný výsledek smoke testů.
6. Pokračovat M1, M2… přes `CURSOR_CONTINUE_PROMPT.md`; vždy s testy a kontrolním bodem.

## 9. Ověřené podklady

- Files build: https://www.files.community/docs/contributing/building-from-source
- Files code + license: https://github.com/files-community/Files
- Files AGENTS: https://github.com/files-community/Files/blob/main/AGENTS.md
- Files FTP vs SFTP: https://www.files.community/docs/features/ftp
- Microsoft WinUI CI: https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/ci-for-winui3
- Unpackaged Windows App SDK: https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/unpackage-winui-app
- Files terminal behavior: https://www.files.community/docs/features/terminal
