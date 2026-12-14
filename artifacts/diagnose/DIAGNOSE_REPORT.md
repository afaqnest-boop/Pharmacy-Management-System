# تقرير تشخيص (DIAGNOSE ONLY) — PharmacyManagement

**Branch:** `develop` (tracks `origin/develop`)  
**Date:** 2026-03-13  
**Pass rule:** one build → one test run → one seed attempt → report → **STOP**  
**Live DB:** `%LocalAppData%\PharmacyManagement\pharmacy.db` — **not wiped, not seeded**

---

## نتيجة البناء / Build result

| Item | Result |
|------|--------|
| Command | `dotnet build PharmacyManagement.sln -c Debug` |
| Outcome | **FAILED** |
| Errors | 1 |
| Warnings | 0 |

**Compiler error:**

```
D:\صيدلية\src\Pharmacy.Data\Database\DatabaseInitializer.cs(75,18): error CS1002: ; expected
```

**Observed cause (read-only):** line 75 contains stray text `image.png` immediately before `if (GetCurrentVersion(conn) < 9)`, which is invalid C# and blocks compilation of `Pharmacy.Data` and all dependents.

**Working tree note:** `git status` showed `M src/Pharmacy.Data/Database/DatabaseInitializer.cs` at diagnose time (local modification vs `origin/develop`).

---

## الاختبارات / Tests

| Item | Result |
|------|--------|
| Command | `dotnet test PharmacyManagement.sln -c Debug --nologo --no-restore` |
| Outcome | **Did not execute any tests** (blocked by same build failure) |
| Total | **n/a** (0 discovered/run) |
| Passed | 0 |
| Failed | 0 |
| Skipped | 0 |
| Hang (>2 min) | none |

**Failure message (suite-level):**

```
Pharmacy.Core -> ...\Pharmacy.Core.dll
DatabaseInitializer.cs(75,18): error CS1002: ; expected [Pharmacy.Data.csproj]
```

**Existing suites present but not run (for inventory only):**

- `tests/Pharmacy.Tests` — auth, POS/checkout, purchases, AR/AP, FEFO/expired stock, batches, sync, reports, medicine registration, user activity
- `tests/Pharmacy.Desktop.Tests` — CheckoutDialog init/flow  
Tests use temp DB paths under `%TEMP%` (e.g. `pharmacy_test_*.db`); they do not target live LocalAppData by design.

---

## البيانات التجريبية / Seed

### Official product seed

| Mechanism | Status |
|-----------|--------|
| `DatabaseInitializer.SeedDefaultsIfNeeded` | Exists — seeds **Admin** (`admin`/`1234`), SyncState, AppSettings only |
| Full trial/demo seed command | **Not present** in product source |
| SQL fixture for FEFO/POS/AP/AR trial pack | **Not present** |

### Seed attempt this pass

| Action | Target | Result |
|--------|--------|--------|
| Copy live DB → `artifacts/diagnose/pharmacy-trial-copy.db` | copy only | OK (323584 bytes) |
| Run existing `artifacts/sync-tab/seed-tmp` with `PHARM_DB` = copy | copy only | OK — SyncOutbox `before=17` → `after=29` (+12 Pending rows) |
| `artifacts/pos-discount-reason/SeedTestMed` | hardcodes live LocalAppData | **BLOCKED** (would violate live-DB rule) |
| Create Cashier + multi-batch FEFO + customer AR + supplier AP + low stock via product API | requires new seed feature/scripts | **BLOCKED** — skipped (no new features) |

### Snapshot of trial **copy** after outbox seed (not live)

| Metric | Count |
|--------|------:|
| users | 1 |
| admins | 1 |
| cashiers | 0 |
| medicines (active) | 1 |
| batches | 1 |
| expired_batches | 0 |
| near_expiry_30d | 0 |
| customers | 0 |
| suppliers | 0 |
| sales | 1 |
| discount_sales | 1 |
| purchases | 0 |
| SyncOutbox | 29 |

### Created vs blocked (trial coverage checklist)

| Desired trial data | Created this pass? | Notes |
|--------------------|--------------------|-------|
| Admin user | Already on copy | Default seed / existing data |
| Cashier user | **Blocked** | No product trial seed |
| Medicines + FEFO batches (near-expiry/expired) | **Blocked** | Copy has 1 batch, no expired/near-expiry |
| POS cash sale path | Not seeded | Copy already has 1 sale (discount_sales=1) — not expanded |
| Partial/AR sale + customer | **Blocked** | customers=0 |
| Purchase + supplier AP | **Blocked** | suppliers=0, purchases=0 |
| Low stock | **Blocked** | No trial seed |
| Discount-with-reason sale | Partially present on copy | 1 discounted sale already; not newly seeded |
| Sync outbox sample | **Created on copy only** | +12 via `seed-tmp` |

### Minimal seed steps (manual / future — not executed beyond above)

1. Fix compile blocker in `DatabaseInitializer.cs` (remove stray `image.png`) — **out of scope for this pass**.
2. Initialize empty DB via app/tests → get Admin from `SeedDefaultsIfNeeded`.
3. Via UI or services: add Cashier (`Role=Cashier`, AllowedTabs default), customer, supplier, medicines with multiple batches (past / +15d / +1y expiry), reorder levels for low stock, one cash sale, one partial/AR sale, one purchase with remaining AP, optional SyncOutbox pending rows on a **non-live** DB.
4. Do **not** run `SeedTestMed` against LocalAppData as currently written.

---

## مخاطر وظيفية مرصودة / Observed functional risks

*(From this pass’s failures/logs only — no speculative redesign.)*

1. **Solution does not build** — stray `image.png` token in `DatabaseInitializer.cs:75` → `CS1002`. Blocks Desktop app rebuild and the entire test suite.
2. **No automated verification this pass** — test counts unknown until compile is restored; regressions (POS, FEFO, AR/AP, sync) cannot be confirmed green/red from this run.
3. **No first-party trial-data pipeline** — realistic FEFO/AR/AP/cashier coverage cannot be applied without new tooling or UI manual entry; artifact `SeedTestMed` is unsafe for live DB (hardcoded LocalAppData path).
4. **Live DB left untouched for inventory/history** — copy-only outbox insert; live path not modified by seed tools in this pass.

---

## NOT fixed — awaiting instructions

- Compile error / stray `image.png` in `DatabaseInitializer.cs` — **NOT fixed**
- Test failures — **n/a (suite did not run)** — **NOT fixed**
- Full trial seed — **NOT implemented / NOT fixed**
- No second build, no re-test, no bugfix loop

**Status: diagnose pass complete. Waiting for instructions.**
