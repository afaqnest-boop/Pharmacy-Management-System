import sqlite3

db = r"d:\صيدلية\artifacts\diagnose\pharmacy-trial-copy.db"
c = sqlite3.connect(db)
queries = [
    ("users", "SELECT COUNT(*) FROM Users"),
    ("cashiers", "SELECT COUNT(*) FROM Users WHERE Role='Cashier'"),
    ("admins", "SELECT COUNT(*) FROM Users WHERE Role='Admin'"),
    ("medicines", "SELECT COUNT(*) FROM Medicines WHERE DeletedAtUtc IS NULL"),
    ("batches", "SELECT COUNT(*) FROM MedicineBatches"),
    ("expired_batches", "SELECT COUNT(*) FROM MedicineBatches WHERE ExpiryDate < date('now')"),
    ("near_expiry_30d", "SELECT COUNT(*) FROM MedicineBatches WHERE ExpiryDate >= date('now') AND ExpiryDate <= date('now','+30 day')"),
    ("low_stock_meds", "SELECT COUNT(*) FROM Medicines m WHERE DeletedAtUtc IS NULL AND (SELECT IFNULL(SUM(QuantityRemaining),0) FROM MedicineBatches b WHERE b.MedicineId=m.Id) <= m.ReorderLevel"),
    ("customers", "SELECT COUNT(*) FROM Customers"),
    ("suppliers", "SELECT COUNT(*) FROM Suppliers"),
    ("sales", "SELECT COUNT(*) FROM Sales"),
    ("discount_sales", "SELECT COUNT(*) FROM Sales WHERE DiscountMinor > 0"),
    ("purchases", "SELECT COUNT(*) FROM Purchases"),
    ("outbox", "SELECT COUNT(*) FROM SyncOutbox"),
]
for name, sql in queries:
    try:
        print(f"{name}={c.execute(sql).fetchone()[0]}")
    except Exception as e:
        print(f"{name}=ERROR:{e}")
