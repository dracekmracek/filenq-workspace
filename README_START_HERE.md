# FilenQ Workspace — startovní balíček pro Cursor

1. **Nejdříve přečti** `IMPLEMENTATION_PLAN.md`.
2. Na Macu vytvoř pracovní adresář pro aplikaci a otevři jej v Cursoru.
3. Založ soukromý GitHub repozitář pro vlastní vývoj; nepřebírej branding Files.
4. Po načtení/klonování repozitáře zkopíruj `.cursor/rules/filenq-engineering.mdc` do stejné cesty uvnitř projektu (nepřepisuj existující `AGENTS.md`). Tato pravidla udrží chování Cursoru i mezi chaty.
5. V Cursor Agent vlož celý obsah `CURSOR_MASTER_PROMPT.md`.
6. Nech nejdříve dokončit **M0** — fork/zdrojový audit, Windows CI build, licenční kontrola, distribuční artifact, RDP spike.
7. Na schváleném Windows PC testuj skutečný build podle `WINDOWS_TEST_CHECKLIST.md`. Neinstaluj neschválené aplikace na firemní zařízení.
8. Pro další kroky vlož `CURSOR_CONTINUE_PROMPT.md`. Stav projektu má Cursor průběžně zapisovat do `docs/IMPLEMENTATION_STATUS.md`.

Balíček je **zadání a plán**, nikoli vytvořená aplikace. Build Files a technické integrace zatím nebyly provedeny.
