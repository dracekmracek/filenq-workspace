Continue implementing FilenQ Workspace from the current repository state.

Before changing code:
1. Read AGENTS.md, .editorconfig, docs/IMPLEMENTATION_STATUS.md, docs/ARCHITECTURE.md, docs/IMPLEMENTATION_ROADMAP.md, and the latest CI results.
2. Read git status and the last relevant changes. Preserve existing user changes and upstream code.
3. Identify the *single highest-priority uncompleted milestone* whose prerequisites have passed. Do not jump ahead.
4. Verify the previous milestone's Definition of Done and report any incomplete Windows-only manual test explicitly.

Work on the smallest meaningful production-quality vertical slice. Implement genuine behavior with tests, connection lifecycle, errors, cancellation, and necessary UI states. Never mark a UI mock as a functional implementation. Run every test available in the current environment, and request/prepare the Windows CI workflow when Windows compilation is required.

Update docs/IMPLEMENTATION_STATUS.md, docs/TEST_MATRIX.md, docs/KNOWN_LIMITATIONS.md and docs/NEXT_TASK.md with exact evidence and commands, then summarize changed files, tests actually run, Windows build status, outstanding risks, and the next step.

Do not touch production endpoints or use real credentials. Do not auto-push or publish without authorization. Stop at a genuine blocker instead of inventing test results.
