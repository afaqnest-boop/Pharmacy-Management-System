using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class CustomerDebtCollectionUiTests
{
    [Fact]
    public void Sidebar_OpensDebtCollection_NextToQuickReturn_AndCollectsWithoutInvoiceSelection()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = services.Medicines.Save(new Medicine { ArabicName = "دواء شاشة التحصيل", SalePriceMinor = 2_000, IsActive = true }, admin.Id);
            services.Medicines.AddOrAdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 400, StockMovementTypes.PurchaseIn, null, admin.Id);
            var customer = services.Customers.Save(new Customer { Name = "زبون التحصيل", Phone = "777333", OpeningDebtMinor = 1_000 }, admin.Id);
            services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = customer.Id,
                PaidAmountMinor = 0,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 2_000 }]
            });

            using var main = new MainForm(services)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2400, -2400),
                Size = new Size(1280, 800)
            };
            main.Show();
            Application.DoEvents();
            main.ToggleNavSectionForTests("العملاء والصندوق");
            Application.DoEvents();
            var quick = Nav(main, "nav_quick-return");
            var collect = Nav(main, "nav_customer-debt-collection");
            Assert.Equal("تحصيل ديون العملاء", collect.Label);
            Assert.True(collect.Top > quick.Top);
            main.NavigateTo(AppNavKeys.DebtCollection);
            Application.DoEvents();

            var screen = main.Controls.OfType<Control>().SelectMany(Flatten).OfType<CustomerDebtCollectionControl>().Single();
            screen.SearchForTests("");
            Assert.Equal(0, screen.MatchCount);
            screen.SearchForTests("زبون التحصيل");
            Assert.Equal(1, screen.MatchCount);
            screen.SearchForTests("777333");
            Assert.Equal(1, screen.MatchCount);
            screen.SelectMatchForTests(0);
            Assert.Equal(customer.Id, screen.SelectedCustomerId);
            Assert.Equal(3_000, screen.OutstandingMinor);
            Assert.DoesNotContain(screen.Controls.OfType<Control>().SelectMany(Flatten), c => c.Text.Contains("رقم الفاتورة"));

            screen.SetAmountForTests(12m);
            screen.SetMethodForTests(PaymentMethods.Cash);
            screen.ConfirmForTests = _ => false;
            screen.CollectForTests();
            Assert.Equal(3_000, screen.RemainingMinor);
            Assert.Equal(12m, screen.AmountValue);
            Assert.Contains("هل تريد تسجيل التحصيل؟", screen.LastProceedPrompt);
            Assert.Equal(3_000, services.CustomerAccounts.GetAccount(customer.Id).Customer.BalanceMinor);

            screen.ConfirmForTests = prompt =>
            {
                Assert.Contains("هل تريد تسجيل التحصيل؟", prompt);
                Assert.Contains("12.00", prompt.Replace("\u200F", ""));
                return true;
            };
            screen.CollectForTests();
            Assert.Equal(1_800, screen.RemainingMinor);
            Assert.Equal(0m, screen.AmountValue);
            Assert.Contains("18.00", screen.StatusText.Replace("\u200F", ""));
            Assert.Contains("تم تسجيل التحصيل", screen.LastConfirmation);
            Assert.Contains("12.00", screen.LastConfirmation!.Replace("\u200F", ""));
            Assert.Contains("18.00", screen.LastConfirmation.Replace("\u200F", ""));
        });
    }

    [Fact]
    public void Layout_IsRtl_CardIsBounded_FieldsShareOneRow_AndButtonIsNotStretched()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var customer = services.Customers.Save(new Customer { Name = "زبون التخطيط", Phone = "777444", OpeningDebtMinor = 5_000 }, admin.Id);

            int? summaryHeight = null;
            foreach (var width in new[] { 800, 1000, 1300, 1700 })
            {
                using var screen = new CustomerDebtCollectionControl(services);
                using var host = new Form { Size = new Size(1100, 760), StartPosition = FormStartPosition.Manual, Location = new Point(-2400, -2400) };
                // Sized directly: a Form is clamped to the test machine's screen width.
                screen.SetBounds(0, 0, 1100, 720);
                host.Controls.Add(screen);
                AppTheme.PolishText(host);
                host.Show();
                Application.DoEvents();
                // Resize after PolishText: the RTL direction must survive both.
                screen.Dock = DockStyle.None;
                screen.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                screen.Size = new Size(width, 720);
                Application.DoEvents();
                Assert.Equal(width, screen.ClientSize.Width);

                // Nothing selected yet: compact two-column card, RTL captions on the right, values on the left.
                Assert.True(screen.SummaryIsRtl, $"summary flipped to LTR at {width}");
                Assert.True(screen.CaptionsAreRtl);
                Assert.True(screen.SummaryCaptionsRightOfValues);
                Assert.Equal(["العميل:", "الدين المستحق:"], screen.SummaryCaptionTexts);
                Assert.Equal("لم يتم اختيار عميل.", screen.CustomerValueText);
                Assert.Equal("—", screen.OutstandingValueText);
                Assert.True(screen.SummaryFullyVisible);
                summaryHeight ??= screen.SummaryBounds.Height;
                Assert.Equal(summaryHeight, screen.SummaryBounds.Height);
                Assert.True(screen.SummaryBounds.Height <= 80, screen.SummaryBounds.Height.ToString());

                Assert.True(screen.SearchCueFits);
                Assert.True(screen.SearchCueFontSize <= 11f);
                Assert.True(screen.SearchTextPadding.Horizontal >= 20, screen.SearchTextPadding.ToString());

                var card = screen.CardBounds;
                var left = card.Left;
                var right = screen.ClientSize.Width - card.Right;
                Assert.True(Math.Abs(left - right) <= 2, $"margins {left}/{right} at {width}");
                Assert.Equal(width < 960 ? 16 : 24, CustomerDebtCollectionControl.SideMargin(width));
                // The card fills the workspace: the same margin on all four sides, at every width.
                var margin = CustomerDebtCollectionControl.SideMargin(width);
                Assert.Equal(margin, left);
                Assert.Equal(width - 2 * margin, card.Width);
                Assert.Equal(margin, card.Top);
                Assert.True(Math.Abs(screen.ClientSize.Height - card.Bottom - margin) <= 2, $"bottom gap {screen.ClientSize.Height - card.Bottom} at {width}");

                // A late PolishText (as MainForm may run) must not flip the summary back to LTR.
                AppTheme.PolishText(host);
                Application.DoEvents();
                Assert.True(screen.SummaryIsRtl, $"summary flipped by a late PolishText at {width}");
                Assert.True(screen.CaptionsAreRtl);
                Assert.True(screen.SummaryCaptionsRightOfValues);

                var amount = screen.AmountBounds;
                var method = screen.MethodBounds;
                Assert.True(Math.Abs(amount.Top - method.Top) <= 2 && Math.Abs(amount.Height - method.Height) <= 2, $"{amount} vs {method}");
                Assert.True(amount.Left > method.Right, "amount sits at the right (reading start), method to its left");
                Assert.True(amount.Left >= card.Left && method.Right <= card.Right);

                var button = screen.CollectButtonBounds;
                Assert.True(button.Width < card.Width / 2, $"button {button.Width} vs card {card.Width}");
                Assert.True(button.Width >= 200 && button.Height >= 44);
                Assert.True(button.Right <= card.Right && button.Left >= card.Left);
                Assert.True(button.Top > amount.Bottom);

                screen.SearchForTests("زبون التخطيط");
                screen.SelectMatchForTests(0);
                Application.DoEvents();
                Assert.Equal(customer.Id, screen.SelectedCustomerId);
                Assert.Equal("زبون التخطيط", screen.CustomerValueText);
                Assert.Contains("50.00", screen.OutstandingValueText);
                Assert.True(screen.SummaryFullyVisible);
                Assert.True(screen.SummaryIsRtl);
                Assert.Equal(summaryHeight, screen.SummaryBounds.Height);
                screen.Size = new Size(width + 37, 720);
                Application.DoEvents();
                Assert.True(screen.SummaryIsRtl, "RTL survives a later resize");
                Assert.True(screen.SummaryCaptionsRightOfValues);
                Assert.Equal(button.Size, screen.CollectButtonBounds.Size);
            }
        });
    }

    private static SidebarNavItem Nav(Control root, string name) =>
        root.Controls.OfType<Control>().SelectMany(Flatten).OfType<SidebarNavItem>().Single(item => item.Name == name);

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
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_debt_collect_ui_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                services.Cashbox.ConfirmOpening(new Pharmacy.Core.Accounting.OpeningConfirmRequest
                {
                    CountedCashMinor = 10_000,
                    ActingUserId = services.CurrentUser!.Id,
                    ClientRequestId = Guid.NewGuid().ToString("D")
                });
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار تحصيل الديون.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var file = dbPath + suffix;
                if (File.Exists(file))
                    File.Delete(file);
            }
            catch
            {
            }
        }
    }
}
