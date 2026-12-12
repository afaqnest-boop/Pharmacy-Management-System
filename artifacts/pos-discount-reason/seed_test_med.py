import sqlite3
import uuid
from datetime import datetime, timedelta, timezone

db = r"C:\Users\Ameer Aldeen\AppData\Local\PharmacyManagement\pharmacy.db"
conn = sqlite3.connect(db)
cur = conn.cursor()

print("medicines", cur.execute("SELECT COUNT(*) FROM Medicines").fetchone()[0])
print("medicine_cols", [r[1] for r in cur.execute("PRAGMA table_info(Medicines)").fetchall()])
tables = [r[0] for r in cur.execute("SELECT name FROM sqlite_master WHERE type='table' ORDER BY 1").fetchall()]
print("tables", tables)

batch_table = "MedicineBatches" if "MedicineBatches" in tables else ("Batches" if "Batches" in tables else None)
if batch_table:
    print("batch_cols", [r[1] for r in cur.execute(f"PRAGMA table_info({batch_table})").fetchall()])

existing = cur.execute(
    "SELECT Id FROM Medicines WHERE Barcode = ? OR ArabicName = ?",
    ("POS-TEST-001", "دواء تجريبي POS"),
).fetchone()
if existing:
    print("already_seeded", existing[0])
    conn.close()
    raise SystemExit(0)

now = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
med_id = str(uuid.uuid4())
batch_id = str(uuid.uuid4())
expiry = (datetime.now(timezone.utc) + timedelta(days=365)).strftime("%Y-%m-%d")

# Infer required columns from schema and insert minimal row.
med_cols = {r[1]: r for r in cur.execute("PRAGMA table_info(Medicines)").fetchall()}
values = {
    "Id": med_id,
    "Barcode": "POS-TEST-001",
    "ArabicName": "دواء تجريبي POS",
    "ScientificName": "Test Med POS",
    "Category": "تجريبي",
    "PurchasePriceMinor": 5000,
    "SalePriceMinor": 10000,
    "ReorderLevel": 5,
    "IsActive": 1,
    "CreatedAtUtc": now,
    "UpdatedAtUtc": now,
    "SyncStatus": 0,
    "RowVersion": 1,
}
# Keep only columns that exist
insert_cols = [c for c in values if c in med_cols]
placeholders = ", ".join("?" for _ in insert_cols)
col_sql = ", ".join(insert_cols)
cur.execute(
    f"INSERT INTO Medicines ({col_sql}) VALUES ({placeholders})",
    [values[c] for c in insert_cols],
)

if batch_table:
    bcols = {r[1]: r for r in cur.execute(f"PRAGMA table_info({batch_table})").fetchall()}
    bvals = {
        "Id": batch_id,
        "MedicineId": med_id,
        "BatchNumber": "B-POS-1",
        "Quantity": 50,
        "RemainingQuantity": 50,
        "ExpiryDate": expiry,
        "PurchasePriceMinor": 5000,
        "CreatedAtUtc": now,
        "UpdatedAtUtc": now,
        "SyncStatus": 0,
        "RowVersion": 1,
        "CostMinor": 5000,
        "ReceivedAtUtc": now,
    }
    b_insert = [c for c in bvals if c in bcols]
    cur.execute(
        f"INSERT INTO {batch_table} ({', '.join(b_insert)}) VALUES ({', '.join('?' for _ in b_insert)})",
        [bvals[c] for c in b_insert],
    )

conn.commit()
print("seeded", med_id)
conn.close()
