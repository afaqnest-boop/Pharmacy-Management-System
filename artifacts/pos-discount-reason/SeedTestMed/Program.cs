using Microsoft.Data.Sqlite;

var db = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "PharmacyManagement",
    "pharmacy.db");

await using var conn = new SqliteConnection($"Data Source={db}");
await conn.OpenAsync();

await using (var count = conn.CreateCommand())
{
    count.CommandText = "SELECT COUNT(*) FROM Medicines WHERE DeletedAtUtc IS NULL;";
    Console.WriteLine("medicines=" + Convert.ToInt32(await count.ExecuteScalarAsync()));
}

await using (var find = conn.CreateCommand())
{
    find.CommandText = """
        SELECT Id FROM Medicines
        WHERE (Barcode = @Barcode OR ArabicName = @Name) AND DeletedAtUtc IS NULL
        LIMIT 1;
        """;
    find.Parameters.AddWithValue("@Barcode", "POS-TEST-001");
    find.Parameters.AddWithValue("@Name", "دواء تجريبي POS");
    var existing = await find.ExecuteScalarAsync();
    if (existing is string id)
    {
        Console.WriteLine("already_seeded=" + id);
        return;
    }
}

var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
var medId = Guid.NewGuid().ToString();
var batchId = Guid.NewGuid().ToString();
var expiry = DateTime.UtcNow.AddYears(1).ToString("yyyy-MM-dd");

await using (var tx = conn.BeginTransaction())
{
    await using (var insMed = conn.CreateCommand())
    {
        insMed.Transaction = tx;
        insMed.CommandText = """
            INSERT INTO Medicines (
                Id, Barcode, ArabicName, ScientificName, Category, Unit,
                DefaultPurchasePriceMinor, SalePriceMinor, ReorderLevel, IsActive,
                RowVersion, CreatedAtUtc, UpdatedAtUtc)
            VALUES (
                @Id, @Barcode, @ArabicName, @ScientificName, @Category, @Unit,
                @Purchase, @Sale, @Reorder, 1, 1, @Now, @Now);
            """;
        insMed.Parameters.AddWithValue("@Id", medId);
        insMed.Parameters.AddWithValue("@Barcode", "POS-TEST-001");
        insMed.Parameters.AddWithValue("@ArabicName", "دواء تجريبي POS");
        insMed.Parameters.AddWithValue("@ScientificName", "Test Med POS");
        insMed.Parameters.AddWithValue("@Category", "تجريبي");
        insMed.Parameters.AddWithValue("@Unit", "علبة");
        insMed.Parameters.AddWithValue("@Purchase", 5000L);
        insMed.Parameters.AddWithValue("@Sale", 10000L);
        insMed.Parameters.AddWithValue("@Reorder", 5);
        insMed.Parameters.AddWithValue("@Now", now);
        await insMed.ExecuteNonQueryAsync();
    }

    await using (var insBatch = conn.CreateCommand())
    {
        insBatch.Transaction = tx;
        insBatch.CommandText = """
            INSERT INTO MedicineBatches (
                Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining,
                UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc)
            VALUES (
                @Id, @MedicineId, @BatchNumber, @Expiry, @Qty,
                @Cost, 1, @Now, @Now);
            """;
        insBatch.Parameters.AddWithValue("@Id", batchId);
        insBatch.Parameters.AddWithValue("@MedicineId", medId);
        insBatch.Parameters.AddWithValue("@BatchNumber", "B-POS-1");
        insBatch.Parameters.AddWithValue("@Expiry", expiry);
        insBatch.Parameters.AddWithValue("@Qty", 50);
        insBatch.Parameters.AddWithValue("@Cost", 5000L);
        insBatch.Parameters.AddWithValue("@Now", now);
        await insBatch.ExecuteNonQueryAsync();
    }

    tx.Commit();
}

Console.WriteLine("seeded=" + medId);
