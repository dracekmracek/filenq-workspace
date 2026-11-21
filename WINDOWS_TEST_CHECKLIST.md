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

## SSH přihlášení v záložce Hosts a „Open files“ (S1b; kód napsán, nikdy nebyl přeložen na Windows ani spuštěn; jen testovací server a testovací hesla)
- [ ] Řádek hosta má dvě nová tlačítka: „Open files“ a ikonu „SSH logins“. U hosta bez přihlášení otevře „Open files“ nejdřív dialog nového přihlášení a po uložení rovnou otevře soubory. Když je právě otevřený jiný dialog, dialog přihlášení se **neukáže** a nic neřekne (známé omezení, zapsat, jestli to působí jako chyba).
- [ ] Dialog přihlášení: uživatel dostane fokus; prázdná adresa znamená adresu hosta; metoda „Password“ nebo „Private key file“. Neplatné údaje (adresa s mezerou, „Start in folder“ bez úvodního `/`, dvě přihlášení téhož hosta se stejným názvem) ukážou chybu u správného pole; dialog zůstane otevřený a nic se neztratí. Dialog je použitelný i v malém okně (posuvník), Tab prochází pole v rozumném pořadí, Enter a Escape fungují (zapsat, co dělá Enter v poli portu), čtečka obrazovky čte názvy polí; vzhled ve světlém, tmavém a vysoce kontrastním motivu.
- [ ] Heslo „Ask every time“: po uložení se ve Správci pověření Windows (Credential Manager → Windows Credentials) **nic** nepřidá. Heslo „Save in the Windows Credential Manager“ s testovacím heslem: po uložení přibude záznam jen pro tento počítač (zapsat jeho název; nesmí to být firemní ani roamingové pověření); `profiles.json`, log ani schránka heslo **neobsahují**; pole hesla nemá tlačítko pro zobrazení a po zavření dialogu je prázdné. **Je to první spuštění `WindowsSecretStore` na Windows** — zapsat přesný text každé chyby („The password or passphrase could not be saved in the Windows Credential Manager: …“).
- [ ] Nový login nebo login s „Ask every time“, u kterého se zvolí „Save…“ a pole hesla zůstane prázdné: dialog řekne, že se má heslo napsat nebo zvolit „Ask every time“, a nic neuloží.
- [ ] Úprava přihlášení s uloženým heslem: prázdné pole heslo ponechá, vyplněné nahradí. Přepnutí na „Ask every time“, změna metody na klíč, odebrání přihlášení i odebrání celého hosta záznam v Credential Manageru **smažou** (zkontrolovat v Credential Manageru po každém kroku).
- [ ] Uložené heslo ručně smazat v Credential Manageru: „Open files“ se zeptá na heslo jako při prvním spojení (nespadne a nehlásí chybu uložení); úprava přihlášení s prázdným polem to nepozná (známé omezení F11).
- [ ] Soubor s klíčem: tlačítko „Browse...“ otevře výběr souboru z dialogu a vloží cestu; přihlášení klíčem s frází uloženou v Credential Manageru se připojí bez otázky; špatná cesta ke klíči ukáže srozumitelnou chybu spojení.
- [ ] „Open files“: při prvním spojení se zobrazí dialog s otisky klíče serveru **dřív** než dotaz na heslo; po připojení se otevře nová záložka průzkumníku ve složce „Start in folder“ přihlášení, jinak ve složce, ve které server přihlášení začíná. Neexistující „Start in folder“ otevře domovskou složku serveru **bez hlášení** (v logu je jen zpráva, že žádaná složka nešla ukázat). Pod filtrem se během spojování ukáže „Opening the files of …“ s kolečkem, které po skončení zmizí. Nedostupný server ukáže dialog s důvodem a aplikace nezamrzne; odmítnutí otázky (klíč serveru, heslo) neotevře nic a nic nehlásí.
- [ ] Dvě přihlášení jednoho hosta: „Open files“ nabídne výběr; menu „SSH logins“ má položku pro každé z nich („Open files“, „Edit...“, „Remove...“ s potvrzením) a „Add SSH login...“. Dva různé hosty se stejným přihlášením (stejný server, port a uživatel) se rozliší jen podle názvu: otevře se vždy ten, jehož název je první (známé omezení F9).
- [ ] Přihlášení s agentem nebo keyboard-interactive (jen v ručně upraveném `profiles.json` testovací kopie): v menu je položka „Cannot be opened: …“, úprava ponechá metodu, dokud ji člověk nezmění, a „Open files“ hosta, který nemá nic otevíratelného, to řekne dialogem.
- [ ] „Old servers“ (sbalený panel s varováním): zaškrtnutí se uloží a po znovuotevření dialogu je vidět; zkoušet jen proti testovacímu starému serveru, nikdy proti produkčnímu.
- [ ] Zavřít záložku Hosts během spojování: nezůstane proces ani výjimka v logu a nic se neotevře. Zapsat vše, co vypadá rozbitě; okno se nesmí zavřít chybou.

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
- [ ] **Postup a zrušení kopie (nový kód: `RemoteTransferProgress` a dva háky v `FilesystemOperations.CopyItemsAsync` a `MoveItemsAsync`):** zkopírovat **jeden** velký soubor (stovky MB; rychlost testovacího serveru lze omezit, aby šlo pozorovat) ze serveru do lokální složky, z lokální složky na server a ze serveru na jiný server (dva loginy). Karta ve Status Center má ukazovat jméno souboru, rostoucí procenta, přenesené bajty a rychlost; u kopie mezi servery má pruh projít od 0 do 100 % **jednou**, ne dvakrát, a karta nesmí ukázat „hotovo“ dřív, než je kopie opravdu u konce. Tlačítko Cancel na kartě má zastavit probíhající přenos během několika sekund (ne až po dokončení souboru) a nesmí se objevit chybový dialog; zapsat, co po zrušení zůstalo v cílové složce (po stahování může zůstat soubor `*.part`, to je známé chování, `docs/KNOWN_LIMITATIONS.md`, G5). Kopie **více** položek najednou počítá položky jako dřív (záměr: pruh by se pro každý soubor vracel na nulu). Dvojklik na soubor (stažení pro úpravu) kartu ani Cancel **nemá** (známé omezení I3). Že se karta a token dostanou do úložných tříd přes `AsyncLocal`, bylo jen odvozeno z pravidel frameworku, **nikdy pozorováno**: zůstane-li karta na 0 % nebo Cancel nepřeruší přenos, nahlásit to s údajem, zda šlo o jednu položku.
- [ ] **Uložení do souboru ve složce, kam uživatel nesmí zakládat soubory (nový kód: `RemoteEdit.AllowWriteInPlaceAsync`, `RemoteInteraction.AskWriteInPlaceAsync`, `RemoteEditService.OfferWriteInPlaceAsync`):** na testovacím serveru vytvořit složku s právy `chmod 555` a v ní soubor s právy `644` ve vlastnictví testovacího uživatele (jiný než root), otevřít ho dvojklikem, změnit a uložit v programu. Po 2 s klidu se má objevit **jeden** dialog „Write into the file on the server?“ s vysvětlením rizika (přerušené spojení může nechat soubor neúplný); výchozí tlačítko je „Not now“, Enter ani zavření okna nesmí souhlasit. „Not now“: oznámení, že se změny nepodařilo uložit (zůstávají v pracovní kopii), a stejný dialog se pro tento otevřený soubor už nezobrazí. „Write into the file“: změna je na serveru (ověřit obsah; vlastník, skupina a práva souboru se nezměnily; ve složce nezůstal soubor `.filenq-*.tmp`) a další uložení téhož souboru se odešle bez další otázky. Pak totéž se souborem s právy `444` ve složce `555`: po „Write into the file“ se má zobrazit zpráva, že se změny na server nedostaly, a soubor na serveru se nezměnil. Soubor ve složce s právy `755` se ukládá bez jakékoli otázky. Zavřít a znovu otevřít soubor ze složky `555`: otázka se vrátí (souhlas se nepamatuje a nastavení pro trvalý souhlas neexistuje, `docs/KNOWN_LIMITATIONS.md`, I11). Server s Windows OpenSSH nebyl zkoumán.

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
