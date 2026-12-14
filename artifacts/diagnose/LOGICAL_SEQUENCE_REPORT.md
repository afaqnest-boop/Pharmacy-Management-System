# Logical operations diagnose — PharmacyManagement

**Branch:** develop  
**Pass:** one build (after test-compile usings) → one `dotnet test` → report → **STOP**  
**Live DB:** not touched  
**Temp DBs only** via `TestDatabaseFixture` / `%TEMP%`

---

## Build

| Item | Result |
|------|--------|
| `dotnet build PharmacyManagement.sln -c Debug` | **Succeeded** (0 errors, 0 warnings) |

---

## Test run (one pass)

| Project | Passed | Failed | Skipped | Total |
|---------|-------:|-------:|--------:|------:|
| Pharmacy.Tests | 76 | **1** | 0 | 77 |
| Pharmacy.Desktop.Tests | 2 | 0 | 0 | 2 |
| **Combined** | **78** | **1** | **0** | **79** |

### Failed test

| Name | Message | Hypothesis |
|------|---------|------------|
| `LogicalSequenceCoverageTests.Seq9_SyncReject_DoesNotCorruptLocalSaleOrStock` | `ArgumentException: البيع الآجل أو الدفع الجزئي يتطلب اختيار عميل مسجّل.` | **Diagnose gap-filler setup error**, not a sync/stock bug: sale net was `2×2000=4000` but `PaidAmountMinor=2000` → treated as partial without customer and rejected *before* sync. Existing `SyncEngineTests` (passed) already cover reject/dead-letter without corrupting local catalog. |

---

## Sequences 1–10

| # | Sequence | Verdict | Evidence (existing / gap-fill) |
|---|----------|---------|--------------------------------|
| 1 | Cash sale + discount reason + FEFO + no negative stock | **PASS** | `PurchaseAndSale_UsesFefoBatchDeduction_…` stores `DiscountReason`; `Seq1_DiscountWithoutReason_IsRejected_…` **passed** (rejects blank reason; stock untouched); FEFO/cost snapshot in same FEFO test; insufficient stock rejected in `InsufficientAndExpired_Rejected_NoNegativeStock` |
| 2 | Partial/credit → AR → payment allocation | **PASS** | `FullyPaid_Partial_Unpaid_Rules`, `SubsequentPayments_History_AndBalance`, `MultiInvoice_ExplicitAllocation`, `CreditSale_DeductsStock_AndPersists` |
| 3 | Void restores batches | **PASS** | `VoidSale_RestoresStockAndExcludesFromCompletedSalesReport` |
| 4 | Expired unsellable; near-expiry OK; FEFO earlier first | **PASS** | `ExpiredStockSalesTests`, `Receive_ExpiredBatch_IncreasesStock_ButIsNotSellable`, FEFO multi-batch sale tests |
| 5 | Purchase receive → stock/AP → supplier payments | **PASS** | `PurchaseReceivingTests`, `SupplierAccountsAndPaymentsTests` (partial/full/unpaid + allocations) |
| 6 | Manual Adjustment + qty rules | **PASS** (service) | `NonNegativeBatchQuantityTests`, `InventoryCountTests.Complete_AppliesBatchSafeAdjustments_…`; **admin-only mutate is UI-gated** (`InventoryControl` / count complete) — no repository ACL assertion |
| 7 | Unique batch (medicine, lot, expiry) | **PASS** — **merge** | Same `(MedicineId, BatchNumber, ExpiryDate)` **merges qty** and keeps earlier unit cost while stock remains (`RepeatedPurchase_MergesBatch_…`). Different lot/expiry → separate batches (`DifferentBatchNumberOrExpiry_RemainsASeparateBatch`). Not a hard reject of duplicates. |
| 8 | Permissions / last admin | **PASS** | `CannotDeactivateLastActiveAdmin`; `CreateUser_StoresJobDescription_AndAllowedTabs`; `AdminDefaults_IncludeAllNavTabs`; `Seq8_CashierDefaults_…` **passed** (cashier excludes Settings/Users/Reports; includes InventoryCount) |
| 9 | Sync outbox enqueue; fail ≠ corrupt local | **PASS** (existing) / **gap-fill FAIL** | `SyncCoordinator_FlushesPendingOutbox_AndIsolatesDeadLetters` + transient retry **passed**. New Seq9 failed due to underpayment fixture (above). Sale+outbox enqueue also covered in FEFO purchase/sale test. |
| 10 | Backup path ≠ overwrite live | **PASS** | `BackupAndRestore_PreservesDataSafely` (temp backup file); `Seq10_BackupPath_IsSeparateFromLivePharmacyDb` **passed** (`Backups` dir vs `pharmacy.db`) |

---

## Invariant violations found

**None in production code from this pass.**  
The single failure is attributable to incorrect paid amount in the new diagnose Seq9 test (partial payment without customer).

---

## Gaps not covered by automated assertions

1. **Discount reason omitted from printed receipt** — no unit test on `ReceiptPrinter` (grep shows no `DiscountReason` in Printing); enforced in POS UI + DB column only.
2. **Admin-only inventory mutation** — enforced in Desktop UI (`Role == Admin`), not in `MedicineRepository.AddOrAdjustBatch` / count complete API.
3. **UI automation** of POS/checkout dialogs — Desktop tests cover checkout init only; flows asserted at repository/service level.
4. **Demo DB** (`pharmacy-demo.db`) — not used this pass; all sequences ran on isolated temp DBs.
5. **Last admin delete** (vs deactivate) — deactivate covered; hard-delete path not separately named in failures (verify if distinct code path exists when reviewing next).

---

## NOT fixed — awaiting instructions

- No production patches applied.
- Failing diagnose test `Seq9_…` left as-is (fixture underpayment).
- No second test re-run after analysis.

**Status: diagnose complete. STOP.**
