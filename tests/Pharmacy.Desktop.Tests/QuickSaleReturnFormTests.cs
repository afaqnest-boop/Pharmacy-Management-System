using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class QuickSaleReturnFormTests
{
    [Fact]
    public void Administrator_SearchesByBarcode_PostsCalculatedRefund_AndKeepsPriceReadOnly()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء سريع",
                Barcode = "998877",
                SalePriceMinor = 500,
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                10, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 1000,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 2, UnitPriceMinor = 500 }]
            });

            using var pos = new PosControl(services);
            Assert.DoesNotContain(pos.Controls.OfType<Control>().SelectMany(Flatten), control => control.Text == "مرتجع سريع للعميل");
            Assert.DoesNotContain(pos.Controls.OfType<Control>().SelectMany(Flatten), control => control.Text == "سجل المبيعات");

            using var main = new MainForm(services)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2400, -2400),
                WindowState = FormWindowState.Normal,
                Size = new Size(1280, 800)
            };
            main.Show();
            Application.DoEvents();
            Assert.False(services.IsDemo);
            Assert.False(main.DemoBannerVisible);
            Assert.DoesNotContain(main.Controls.OfType<Control>().SelectMany(Flatten), c => c.Name == "demo_banner");
            main.ToggleNavSectionForTests("التشغيل اليومي");
            Application.DoEvents();
            var posNav = NavItem(main, "nav_pos");
            var returnNav = NavItem(main, "nav_quick-return");
            Assert.True(returnNav.Visible);
            Assert.Equal("مرتجع سريع", returnNav.Label);
            Assert.True(returnNav.Top > posNav.Top);
            main.NavigateTo(AppNavKeys.QuickReturn);
            Application.DoEvents();
            var form = main.Controls.OfType<Control>().SelectMany(Flatten).OfType<QuickSaleReturnControl>().Single();
            Assert.True(form.Visible);
            Assert.True(form.PriceColumnReadOnly);
            Assert.Contains("قيمة المرتجع", form.PreviewText);
            Assert.Contains("المبلغ المخصوم من الدين", form.PreviewText);
            Assert.Contains("المبلغ النقدي المسترد", form.PreviewText);
            Assert.Contains("الدين المتبقي", form.PreviewText);
            Assert.Contains(form.Controls.OfType<Control>().SelectMany(Flatten), control => control.Text.Contains("خصم قيمة المرتجع من ديون العميل"));
            Assert.False(form.ApplyDebtCancellation);
            Assert.DoesNotContain("إلغاء الدين", form.PreviewText);
            Assert.True(form.PreviewLabelHeight >= form.PreviewPreferredHeight);
            Assert.True(form.LinesGridHeight >= 140);
            var debtCaption = form.Controls.OfType<Control>().SelectMany(Flatten)
                .OfType<Label>()
                .First(label => label.Text.Contains("خصم قيمة المرتجع من ديون العميل"));
            Assert.True(debtCaption.Width >= TextRenderer.MeasureText(
                debtCaption.Text.Replace("\u200F", "", StringComparison.Ordinal), debtCaption.Font).Width);
            Assert.Equal(0, form.LineCount);
            Assert.True(form.CanPost);
            Assert.False(form.PostButtonEnabled);
            form.Search("998877");
            Assert.Equal(1, form.LineCount);
            Assert.True(form.PostButtonEnabled);
            Assert.Equal(2, form.Remaining(medicine.Id));
            form.SetQuantities(medicine.Id, 2, 0);
            form.SelectRefundMethod(PaymentMethods.Cash);
            Assert.Equal(1000, form.PreviewMerchandiseMinor);
            Assert.Equal(0, form.PreviewDebtMinor);
            Assert.Equal(1000, form.PreviewRefundMinor);
            Assert.Equal(0, form.PreviewRemainingDebtMinor);
            form.ReturnReason = "إرجاع بدون فاتورة";
            form.ConfirmForTests = _ => true;
            form.RequestPost();

            Assert.StartsWith("QRET-", form.PostedReturnNumber);
            Assert.NotNull(form.PostedReceipt);
            var lines = ReturnReceiptLayout.Lines(form.PostedReceipt!, thermal: true, "ر.ي");
            Assert.Contains("سند مرتجع سريع", lines);
            Assert.Contains(lines, line => line.Contains("بدون فاتورة"));
            Assert.Contains(lines, line => line.Contains("المبلغ النقدي المسترد:"));
            Assert.DoesNotContain(lines, line => line.Contains("إلغاء الدين"));
        });
    }

    [Fact]
    public void Administrator_SearchesCustomersByName_InsteadOfBrowsingTheFullList()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var match = services.Customers.Save(new Customer { Name = "أحمد الزبون", Phone = "777111" }, admin.Id);
            services.Customers.Save(new Customer { Name = "عميل آخر", Phone = "777222" }, admin.Id);

            using var form = new QuickSaleReturnControl(services);
            using var host = Show(form);
            form.ApplyDebtCancellation = true;
            form.SearchCustomers("");
            Assert.Equal(0, form.CustomerMatchCount);
            form.SearchCustomers("أحمد");
            Assert.Equal(1, form.CustomerMatchCount);
            Assert.True(form.LinesGridHeight >= 140);
            form.SelectCustomer(match.Id);
            Assert.Equal(match.Id, form.SelectedCustomerId);
            Assert.Equal("أحمد الزبون", form.SelectedCustomerName);
            Assert.Equal(0, form.CustomerMatchCount);
            form.SearchCustomers("777222");
            Assert.Equal(1, form.CustomerMatchCount);
            Assert.Null(form.SelectedCustomerId);
        });
    }

    [Fact]
    public void Cashier_CanPreview_ButCannotPost()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var cashier = services.Users.Create("cashier-quick-ui", "1234", "كاشير", UserRoles.Cashier, actingUserId: admin.Id);
            var medicine = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء العرض",
                Barcode = "112233",
                SalePriceMinor = 700,
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                5, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 700,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 700 }]
            });

            services.CurrentUser = cashier;
            using var form = new QuickSaleReturnControl(services);
            using var host = Show(form);
            Assert.False(form.CanPost);
            Assert.False(form.PostButtonEnabled);
            form.Search("دواء العرض");
            Assert.True(form.ResultCount >= 1);
            form.ConfirmForTests = _ => true;
            form.RequestPost();
            Assert.Null(form.PostedReturnNumber);
            Assert.Contains("صلاحية", form.StatusMessage);
        });
    }

    [Fact]
    public void ZeroRemainingItems_AreHiddenByDefault_AndShownDimmedWhenTheFilterIsOn()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء بلا متبقي",
                Barcode = "990011",
                SalePriceMinor = 500,
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                10, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            var customer = services.Customers.Save(new Customer { Name = "زبون آجل" }, admin.Id);
            services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = customer.Id,
                PaidAmountMinor = 0,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 500 }]
            });

            using var form = new QuickSaleReturnControl(services);
            using var host = Show(form);
            Assert.False(form.ShowZeroRemaining);
            Assert.Contains(Flatten(form), control => control.Text.Contains("إظهار الأصناف ذات المتبقي 0"));

            form.Search("دواء بلا");
            Assert.Equal(0, form.ResultCount);
            form.Search("990011");
            Assert.Equal(0, form.LineCount);
            Assert.Contains("ليس له متبقٍ قابل للإرجاع", form.StatusMessage);

            form.ShowZeroRemaining = true;
            form.Search("دواء بلا");
            Assert.Equal(1, form.ResultCount);
            Assert.Equal(1, form.ZeroRemainingResultCount);
            var results = Flatten(form).OfType<Krypton.Toolkit.KryptonDataGridView>().First(g => g.Columns.Contains("Barcode"));
            Assert.Contains("لا يوجد متبقٍ", Convert.ToString(results.Rows[0].Cells["Remaining"].Value));
            Assert.Equal(AppTheme.TextMuted, results.Rows[0].DefaultCellStyle.ForeColor);

            form.ShowZeroRemaining = false;
            Assert.Equal(0, form.ResultCount);
        });
    }

    [Fact]
    public void Administrator_RemovesMistakenReturnRow_ByButtonAndDeleteKey_AndTotalsRevert()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء الحذف",
                Barcode = "445566",
                SalePriceMinor = 500,
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                10, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 1000,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 2, UnitPriceMinor = 500 }]
            });

            using var form = new QuickSaleReturnControl(services);
            using var host = Show(form);
            var grid = Flatten(form).OfType<Krypton.Toolkit.KryptonDataGridView>().First(g => g.Columns.Contains("Resellable"));
            var delete = Flatten(form).OfType<Krypton.Toolkit.KryptonButton>().First(b => b.Text == "حذف");
            var emptyPreview = form.PreviewText;
            Assert.False(form.DeleteButtonEnabled);

            foreach (var useKey in new[] { false, true })
            {
                form.Search("445566");
                Assert.Equal(1, form.LineCount);
                Assert.Equal(1, grid.Rows.Count);
                Assert.True(form.PostButtonEnabled);
                Assert.True(form.DeleteButtonEnabled);
                form.SetQuantities(medicine.Id, 2, 0);
                Assert.Equal(1000, form.PreviewMerchandiseMinor);
                Assert.NotEqual(emptyPreview, form.PreviewText);

                if (useKey)
                {
                    var onKeyDown = typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                    onKeyDown.Invoke(grid, [new KeyEventArgs(Keys.Delete)]);
                }
                else
                {
                    delete.PerformClick();
                }

                Assert.Equal(0, form.LineCount);
                Assert.Equal(0, grid.Rows.Count);
                Assert.False(form.PostButtonEnabled);
                Assert.False(form.DeleteButtonEnabled);
                Assert.Equal(0, form.PreviewMerchandiseMinor);
                Assert.Equal(0, form.PreviewRefundMinor);
                Assert.Equal(emptyPreview, form.PreviewText);
            }
        });
    }
    [Fact]
    public void Administrator_LoadsReturnableItemsByInvoiceNumber_AndUnknownInvoiceLeavesListUnchanged()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var first = services.Medicines.Save(new Medicine { ArabicName = "دواء فاتورة أ", Barcode = "110011", SalePriceMinor = 500, IsActive = true }, admin.Id);
            var second = services.Medicines.Save(new Medicine { ArabicName = "دواء فاتورة ب", Barcode = "110022", SalePriceMinor = 300, IsActive = true }, admin.Id);
            foreach (var medicine in new[] { first, second })
            {
                services.Medicines.AddOrAdjustBatch(
                    medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    10, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            }
            var sale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 1900,
                Items =
                [
                    new SaleCheckoutItemRequest { MedicineId = first.Id, Quantity = 2, UnitPriceMinor = 500 },
                    new SaleCheckoutItemRequest { MedicineId = second.Id, Quantity = 3, UnitPriceMinor = 300 }
                ]
            });

            using var form = new QuickSaleReturnControl(services);
            using var host = Show(form);
            Assert.False(form.PostButtonEnabled);

            form.LoadInvoice("INV-DOES-NOT-EXIST");
            Assert.Equal(0, form.LineCount);
            Assert.Contains("لم يتم العثور على الفاتورة", form.StatusMessage);
            Assert.False(form.PostButtonEnabled);

            form.LoadInvoice(sale.InvoiceNumber);
            Assert.Equal(2, form.LineCount);
            Assert.Equal(2, form.Remaining(first.Id));
            Assert.Equal(3, form.Remaining(second.Id));
            Assert.DoesNotContain("لم يتم العثور", form.StatusMessage);
            Assert.True(form.PostButtonEnabled);

            form.LoadInvoice("INV-DOES-NOT-EXIST");
            Assert.Equal(2, form.LineCount);

            form.RemoveSelectedLine();
            Assert.Equal(1, form.LineCount);
            form.RemoveSelectedLine();
            Assert.Equal(0, form.LineCount);
            Assert.False(form.PostButtonEnabled);

            form.Search("110011");
            Assert.Equal(1, form.LineCount);
        });
    }

    [Fact]
    public void CancelInvoice_AppearsOnlyAfterLoadingAnInvoiceTheExistingRulesAllowToCancel()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine { ArabicName = "دواء إلغاء", Barcode = "220011", SalePriceMinor = 500, IsActive = true }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                20, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            var customer = services.Customers.Save(new Customer { Name = "زبون الإلغاء" }, admin.Id);
            Sale Sell(long paid) => services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = customer.Id,
                PaidAmountMinor = paid,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 2, UnitPriceMinor = 500 }]
            });
            var paid = Sell(1000);
            var unpaid = Sell(0);

            using var form = new QuickSaleReturnControl(services);
            using var host = Show(form);
            Assert.False(form.VoidInvoiceVisible);

            form.LoadInvoice(paid.InvoiceNumber);
            Assert.Equal(1, form.LineCount);
            Assert.False(form.VoidInvoiceVisible);

            form.LoadInvoice(unpaid.InvoiceNumber);
            Assert.True(form.VoidInvoiceVisible);
            Assert.Equal(1, form.LineCount);

            form.LoadInvoice("INV-DOES-NOT-EXIST");
            Assert.False(form.VoidInvoiceVisible);
        });
    }
    [Fact]
    public void Layout_NoticeStripCarriesInvoiceReturn_BottomBarDoesNotCrowd_AndVoidHasNoIdleRedFrame()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine { ArabicName = "دواء التخطيط", Barcode = "330011", SalePriceMinor = 500, IsActive = true }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                20, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            var customer = services.Customers.Save(new Customer { Name = "زبون التخطيط" }, admin.Id);
            Sale Sell(long paid) => services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = customer.Id,
                PaidAmountMinor = paid,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 2, UnitPriceMinor = 500 }]
            });
            var partial = Sell(400);
            var unpaid = Sell(0);
            Sell(1000);

            using (var form = new QuickSaleReturnControl(services))
            using (Show(form))
            {
                Assert.False(form.InvoiceReturnInNoticeStrip);

                form.LoadInvoice(partial.InvoiceNumber);
                Application.DoEvents();
                Assert.True(form.InvoiceReturnVisible);
                Assert.True(form.InvoiceReturnInNoticeStrip);
                var button = form.InvoiceReturnButtonBounds;
                var strip = form.NoticeStripSize;
                Assert.True(button.Left >= 0 && button.Top >= 0 && button.Bottom <= strip.Height && button.Right <= strip.Width, $"{button} / {strip}");
                Assert.True(button.Height >= 36, button.ToString());
                Assert.True(button.Left < strip.Width / 2, "the action sits at the strip's far (left) end");

                form.LoadInvoice(unpaid.InvoiceNumber);
                Application.DoEvents();
                Assert.False(form.InvoiceReturnInNoticeStrip);
                Assert.True(form.VoidInvoiceVisible);
                Assert.Equal(AppTheme.InputBorder, form.VoidButtonBorder);
                Assert.True(form.VoidButtonLabelSlack >= 60, form.VoidButtonLabelSlack.ToString());

                form.Search("330011");
                form.ApplyDebtCancellation = true;
                Application.DoEvents();
                var bar = form.OptionsBarClient;
                var items = form.OptionsBarBounds;
                foreach (var (name, rect) in items)
                    Assert.True(bar.Contains(rect), $"{name} {rect} outside {bar}");
                var all = items.ToList();
                for (var i = 0; i < all.Count; i++)
                    for (var j = i + 1; j < all.Count; j++)
                    {
                        var a = Rectangle.Inflate(all[i].Value, 3, 3);
                        Assert.False(a.IntersectsWith(all[j].Value), $"{all[i].Key} {all[i].Value} crowds {all[j].Key} {all[j].Value}");
                    }
                Assert.True(items["reason"].Width >= 200, items["reason"].ToString());
                Assert.True(items["customer"].Width >= 200, items["customer"].ToString());
                Assert.True(items["customer"].Top >= items["reason"].Bottom, "customer search sits on the second row");
            }

            var cashier = services.Users.Create("cashier-layout", "1234", "كاشير", UserRoles.Cashier, actingUserId: admin.Id);
            services.CurrentUser = cashier;
            using (var form = new QuickSaleReturnControl(services))
            using (Show(form))
            {
                form.LoadInvoice(partial.InvoiceNumber);
                Assert.False(form.InvoiceReturnInNoticeStrip);
                Assert.Contains("صلاحية المدير", form.StatusMessage);
            }
            services.CurrentUser = admin;

            using var main = new MainForm(services)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2400, -2400),
                WindowState = FormWindowState.Normal,
                Size = new Size(1100, 760)
            };
            main.Show();
            Application.DoEvents();
            foreach (var text in new[] { "جاهز. عمليات بانتظار الرفع: 11 — انقر لفتح المزامنة", "جاهز. بانتظار الرفع: 1234. متعثرة: 56 — انقر لفتح المزامنة" })
            {
                main.SetStatusTextForTests(text);
                var status = main.StatusLabelStateForTests();
                Assert.True(status.Fits, status.Text);
                Assert.True(status.LabelHeight >= status.TextHeight + 8, $"{status.LabelHeight} < {status.TextHeight} + 8");
            }
        });
    }

    private static Form Show(Control content)
    {
        var host = new Form
        {
            Size = new Size(1200, 860),
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-2000, -2000)
        };
        content.Dock = DockStyle.Fill;
        host.Controls.Add(content);
        host.Show();
        Application.DoEvents();
        return host;
    }

    private static SidebarNavItem NavItem(Control root, string name) =>
        root.Controls.OfType<Control>().SelectMany(Flatten).OfType<SidebarNavItem>().First(item => item.Name == name);

    private static IEnumerable<Control> Flatten(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        {
            foreach (var nested in Flatten(child))
                yield return nested;
        }
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_quick_return_ui_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                services?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار المرتجع السريع.");
        Assert.True(failure is null, failure?.ToString());
        TryDelete(dbPath);
    }

    private static void TryDelete(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var file = path + suffix;
                if (File.Exists(file))
                    File.Delete(file);
            }
            catch
            {
            }
        }
    }
}
