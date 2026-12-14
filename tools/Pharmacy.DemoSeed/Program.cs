using Pharmacy.Data.Database;
using Pharmacy.Data.Demo;

static string? ArgValue(string[] args, string name)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }

    return null;
}

var dbPath = ArgValue(args, "--db") ?? SqliteConnectionFactory.GetDemoDatabasePath();
Console.WriteLine("Demo seed target DB:");
Console.WriteLine(dbPath);
Console.WriteLine("(live pharmacy.db is NOT used)");

var report = DemoSeedService.Run(dbPath);

Console.WriteLine();
Console.WriteLine("Inserted this run:");
Console.WriteLine($"  Users:        {report.UsersInserted}");
Console.WriteLine($"  Medicines:    {report.MedicinesInserted}");
Console.WriteLine($"  Batches:      {report.BatchesInserted}");
Console.WriteLine($"  Customers:    {report.CustomersInserted}");
Console.WriteLine($"  Suppliers:    {report.SuppliersInserted}");
Console.WriteLine($"  Purchases:    {report.PurchasesInserted}");
Console.WriteLine($"  Sales:        {report.SalesInserted}");
Console.WriteLine($"  Adjustments:  {report.AdjustmentsInserted}");
Console.WriteLine($"  SyncOutbox:   {report.OutboxInserted}");
Console.WriteLine($"  ActivityLogs: {report.ActivityInserted}");
Console.WriteLine();
Console.WriteLine("Totals after seed:");
foreach (var (k, v) in report.TotalsAfter.OrderBy(kv => kv.Key))
    Console.WriteLine($"  {k}={v}");
Console.WriteLine();
Console.WriteLine("Login: admin / 1234  (also cashier / 1234 , cashier2 / 1234)");
Console.WriteLine("Open demo data (canonical):");
Console.WriteLine("  " + SqliteConnectionFactory.GetDemoDesktopLaunchCommand());
Console.WriteLine($"  (DB file: {dbPath})");
