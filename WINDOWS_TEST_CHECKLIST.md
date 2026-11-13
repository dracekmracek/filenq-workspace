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
