# Windows testovací checklist — FilenQ Workspace

## Před prvním spuštěním
- [ ] Aplikace je pouze na schváleném testovacím Windows PC (Windows build/arch vyplnit).
- [ ] Build identifikátor, git commit a zdroj stahování odpovídají CI.
- [ ] Způsob instalace je povolený. MSIX je důvěryhodně podepsaný; nejsou vypnuté bezpečnostní ochrany.
- [ ] Testovací SSH, RDP, PostgreSQL a MSSQL jsou neprodukční; testovací data neobsahují citlivé údaje.

## Průzkumník
- [ ] Aplikace se spustí, dá se otevřít dvojpanel a záložka.
- [ ] Copy/move/rename/delete, Undo, drag-and-drop, tags, favorites a preview.
- [ ] 1000/10000 položek, hledání, řazení, změna pohledu a restart app.

## Záložka Hosts (první záložka mimo průzkumník; kód napsán, nikdy nebyl přeložen na Windows ani spuštěn)
- [ ] Příkazová paleta najde příkaz „Hosts“ a otevře záložku; druhé spuštění vybere už otevřenou záložku. Příkaz nemá výchozí zkratku.
- [ ] Přidání hostu (název, adresa, prostředí, štítky, poznámka, složka): host se uloží a je v seznamu seřazen podle názvu. Neplatná adresa (např. `1.2.3`, `host:22`, URL) a duplicitní název ukážou chybu v dialogu; dialog zůstane otevřený a údaje se neztratí.
- [ ] Prostředí „Production“ má výrazný červený štítek, ostatní prostředí neutrální. Úprava i odebrání hostu fungují (potvrzení říká, že se na serveru nic nemění).
- [ ] Filtr: podle názvu, adresy a štítku; více slov znamená, že musí sedět všechna; souhrn „N of M hosts match.“ a text „No host matches the filter.“.
- [ ] Data zůstanou po restartu aplikace. Soubor `profiles.json` ve složce FilenQ v lokálních datech aplikace obsahuje jen testovací údaje; nikde v něm ani v logu nesmí být heslo.
- [ ] Obnova relace: restart s otevřenou záložkou Hosts, včetně případu, kdy je jediná otevřená. Vrátí se jako Hosts (ne jako průzkumník) a aplikace nespadne.
- [ ] Záložku Hosts přetáhnout do nového okna, duplikovat, zavřít a znovu otevřít příkazem pro zavřenou záložku: pokaždé zůstane Hosts; po zavření nezůstane proces ani výjimka v logu.
- [ ] Záložku Hosts přetáhnout na panel průzkumníku: nic se neotevře a záložka se nezavře.
- [ ] S vybranou záložkou Hosts: postranní panel (složka a disk otevřou novou záložku, Nastavení otevře novou záložku, klik na štítek a Properties nic neudělají a nespadnou), nástrojová lišta a panel náhledu jsou vidět a nic nedělají. Zapsat všechno, co vypadá rozbitě; okno se nesmí zavřít chybou.
- [ ] Klávesnice a čtečka obrazovky: Tab projde filtr, tlačítka a řádky; Enter a Escape v dialogu; zkratky okna (nové a zavřít záložku) fungují, když fokus není v textovém poli; řádek se přečte jako „název, adresa, prostředí“.
- [ ] Poškozený `profiles.json` (jen testovací kopie): záložka ukáže varování a nabídne obnovení zálohy a nový začátek; soubor se nikdy nepřepíše sám. Soubor od novější verze: totéž.
- [ ] 10 000 testovacích hostů: otevření záložky, psaní do filtru a rolování jsou plynulé. Zapsat dobu načtení a odezvu filtru (zatím není stanoven rozpočet).
- [ ] Regrese průzkumníku po použití záložky Hosts: dvojpanel, záložky, drag-and-drop a postranní panel se chovají jako dřív.

## Složky na serveru (`sftp://`) a úpravy souborů ze serveru (kód napsán, nikdy nebyl přeložen na Windows ani spuštěn; jen testovací server)
- [ ] Do adresního řádku napsat `sftp://uživatel@testovací-server/` (nebo adresu uloženého hosta): při prvním spojení se zobrazí dialog s otisky klíče serveru **dřív**, než se aplikace zeptá na uživatele nebo heslo; „No“ nic neuloží a nic neodešle; po „Yes“ se zeptá na heslo (případně na frázi klíče) a zobrazí složku. Změněný klíč serveru se odmítne bez otázky a dialog nabídne zapomenutí uloženého klíče.
- [ ] Seznam: plní se po stránkách, složka s 10 000 položkami se otevře bez zamrznutí okna (zapsat dobu), symbolický odkaz se ukáže jako to, na co ukazuje, názvy se zpětným lomítkem se nezobrazí. Server, který neodpovídá, nesmí zablokovat okno; nedostupná složka ukáže důvod v pohledu „location unavailable“.
- [ ] Nová složka, přejmenování, přesun a mazání na serveru (mazání se vždy potvrzuje a nejde do koše); kopie server→lokál, lokál→server a server→server (dva různé loginy); kopie složky je sériová a bez fronty (to je známé omezení).
- [ ] Dvojklik na dokument na serveru (např. `.txt`, `.docx`): stáhne se pracovní kopie do `FilenQ\edits` v lokálních datech aplikace a otevře se v programu určeném pro příponu; po uložení v programu se změna do několika sekund (po 2 s klidu) odešle na server. Ověřit na serveru obsah i oprávnění souboru; při prvním odeslání se zobrazí oznámení. Soubor s příponou programu (`.exe`, `.msi`, `.lnk`, `.dll`) se neotevře a dialog to vysvětlí; skript (`.ps1`, `.bat`) se otevře v editoru a nespustí se.
- [ ] Soubor, který se mezitím na serveru změnil jinou cestou: při uložení se zobrazí dialog konfliktu; výchozí tlačítko nic nemění („Decide later“), „keep the server's file and save mine beside it“ vytvoří `název (my changes).přípona`, „replace“ přepíše soubor na serveru.
- [ ] Zavření okna s čekající úpravou: změna se před zavřením odešle (nejvýše 10 s); když server není dostupný, změna zůstane na disku a oznámení řekne kde.
- [ ] **Pád aplikace během úpravy (nový kód: `RemoteEditService.RecoverAsync`, `RemoteEditRecovery`):** otevřít soubor ze serveru, v programu uložit změnu a **dřív než uplyne 2 s** (nebo s odpojenou sítí k serveru) ukončit proces aplikace ve Správci úloh. Spustit aplikaci znovu: asi po 3 s se zobrazí dialog „Changes that were not sent“ se jménem souboru, serverem a velikostí a časem kopie. Ověřit: „Send the changes now“ odešle změnu (na serveru je nový obsah); „Decide later“ nic nezmění a otázka se vrátí při dalším spuštění; „Discard the changes“ vyžaduje druhý dialog (výchozí tlačítko „Keep the changes“) a teprve po potvrzení se složka v `FilenQ\edits` odstraní. Soubor mezitím změnit na serveru jinou cestou: po „Send the changes now“ se zobrazí dialog konfliktu, nikdy tiché přepsání.
- [ ] Pád bez neodeslané změny (soubor jen otevřen, program ho drží): po restartu se kopie bez změn převezme zpět (uložení v programu se pak odešle) nebo se odstraní; ve `FilenQ\edits` nezůstane složka, která nemá neodeslané změny. Pád v půlce stahování: po restartu po sobě nezůstane nic.
- [ ] Dvě instance aplikace: druhá nesmí převzít složku, kterou první drží (žádné dvojí odeslání, žádný dialog o ní). Ve složce se změnami (testovací kopie) poškodit `.filenq-edit.json`: po startu se zobrazí „A working folder cannot be used“ s cestou a důvodem a složka se nesmaže ani nezmění. Smazat uložený host, ze kterého soubor pocházel: změny se neposílají na uhodnutý server, dialog „Changes that cannot be sent“ říká, kde složka je.
- [ ] V `.filenq-edit.json`, v logu ani v oznámeních nesmí být heslo ani fráze klíče; soubor obsahuje jen cestu souboru, host, port, uživatele, verze a otisk obsahu. Zapsat, zda složka `FilenQ\edits` a soubory v ní dědí oprávnění jen pro uživatele (zatím nezkoumáno).

## Admin moduly
- [ ] SFTP lokal↔server, upload/download, progress, cancel/retry, disconnect, edited file conflict.
- [ ] PowerShell/CMD/WSL pokud dostupný, SSH terminal, escape sequences, resize.
- [ ] PostgreSQL i MSSQL: test connection, browser, SELECT, transaction rollback, timeout, cancel, export.
- [ ] RDP: skutečné embedded okno, klávesnice, resize, více sessions, reconnect a clipboard policy.
- [ ] Monitoring Windows/Linux 30 min, ztráta a návrat spojení.
- [ ] HTTP/API, TCP, DNS, TLS, SSH tunnels, VPN management pokud daný milník dodán.

## Bezpečnost a výkon
- [ ] Žádná hesla/tokeny v logu, clipboard historii ani GitHub Actions artefaktech.
- [ ] Host key a TLS validation nejsou vypnuté.
- [ ] Ověřit idle CPU/RAM, délku startu, souběžné záložky a životnost procesů po zavření.
- [ ] Při výpadku sítě nepřijde k poškození přenášených souborů, ztrátě rozpracovaných transakcí nebo samovolnému re-execute.

## Nahlášení chyby Cursoru
- Git commit / CI run URL (bez interních citlivých údajů):
- Windows verze / architektura:
- Přesné kroky reprodukce:
- Očekávané vs skutečné chování:
- Redigovaný stack trace a lokální diagnostické logy:
- Screenshot bez produkčních dat:
