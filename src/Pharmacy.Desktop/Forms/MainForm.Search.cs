using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Search;
using Pharmacy.Core.Security;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Global search: the window, and opening what was chosen on its own screen.</summary>
public sealed partial class MainForm
{
    private SearchEntry _searchEntry = null!;
    private GlobalSearchForm? _searchForm;

    private void ShowSearch()
    {
        if (_services.CurrentUser is null)
            return;
        // The dashboard is the search page itself.
        if (_activeKey == AppNavKeys.Dashboard && _screens.GetValueOrDefault(_activeKey) is DashboardControl dashboard)
        {
            dashboard.Search.FocusText();
            return;
        }
        if (_searchForm is { IsDisposed: false })
        {
            _searchForm.FocusText();
            return;
        }
        _searchForm = new GlobalSearchForm(SearchAsync);
        // After the window is gone, so that a dialog opened from here belongs to this one.
        _searchForm.ResultChosen += result => BeginInvoke(() => OpenSearchResult(result));
        _searchForm.ShowOver(this);
    }

    private Task<GlobalSearchResponse> SearchAsync(string text, string? kind, CancellationToken cancellation) =>
        _services.Search.SearchAsync(
            new GlobalSearchRequest(_services.RequireUserId(), text, kind, _services.CurrentSettings.CurrencySymbol), cancellation);

    private DashboardControl CreateDashboard()
    {
        var dashboard = new DashboardControl(SearchAsync, DashboardFigures);
        dashboard.ResultChosen += result => BeginInvoke(() => OpenSearchResult(result));
        return dashboard;
    }

    /// <summary>Each figure only for those who may open what it counts: sales totals with the reports, stock with the inventory.</summary>
    private IReadOnlyList<DashboardFigure> DashboardFigures()
    {
        var figures = new List<DashboardFigure>();
        // The stored account too: a permission taken away while its owner is signed in hides the card at the next refresh.
        var stored = _services.CurrentUser is { } signedIn ? _services.Users.GetById(signedIn.Id) : null;
        if (AccessPolicy.SeesTodaySales(_services.CurrentUser) && AccessPolicy.SeesTodaySales(stored))
        {
            var day = _services.Reports.GetDashboardSummary();
            var currency = _services.CurrentSettings.CurrencySymbol;
            var invoices = day.TodaySalesCount == 0 ? "لا فواتير بعد" : $"عدد الفواتير: {day.TodaySalesCount}";
            figures.Add(new("sales", "مبيعات اليوم", Money.Format(day.TodaySalesMinor, currency),
                day.TodayMerchandiseCreditMinor > 0 ? $"{invoices} · بعد خصم المرتجع" : invoices,
                () => OpenFigure<SalesHistoryPanel>(AppNavKeys.SalesLog, log => log.ShowToday())));
        }
        if (CanOpenNav(AppNavKeys.Inventory) && AccessPolicy.CanOpen(stored, AppNavKeys.Inventory))
        {
            var (shortages, empty, expiring) = InventoryControl.CountAlerts(_services);
            figures.Add(new("shortages", "النواقص", shortages.ToString(),
                shortages == 0 ? "كل الأدوية فوق حدها الأدنى" : empty == 0 ? "وصلت إلى حدها الأدنى" : $"نفد منها تماماً: {empty}",
                () => OpenFigure<InventoryControl>(AppNavKeys.Inventory, inventory => inventory.ShowShortages())));
            figures.Add(new("expiry", "قريبة الانتهاء", expiring.ToString(), $"خلال {_services.CurrentSettings.ExpiryAlertDays} يوماً",
                () => OpenFigure<InventoryControl>(AppNavKeys.Inventory, inventory => inventory.ShowNearExpiry())));
        }
        return figures;
    }

    private void OpenFigure<T>(string key, Action<T> show) where T : UserControl
    {
        NavigateTo(key);
        if (_activeKey == key && _screens.GetValueOrDefault(key) is T screen)
            show(screen);
    }

    private void OpenSearchResult(GlobalSearchResult result)
    {
        try
        {
            if (!OpenOnScreen(result))
                ShowSearchMessage("لم يعد هذا السجل متاحاً. ربما حُذف أو تغيّر بعد البحث.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException)
        {
            ShowSearchMessage(ex.Message);
        }
    }

    private void ShowSearchMessage(string message, string title = "بحث شامل")
    {
        if (SearchMessageForTests is not null)
            SearchMessageForTests(message);
        else
            AppTheme.ShowRtlMessage(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>Set by tests, so that no message box waits for a click.</summary>
    public Action<string>? SearchMessageForTests;

    /// <summary>False when the record can no longer be shown. Staying on the current screen by choice is not a failure.</summary>
    private bool OpenOnScreen(GlobalSearchResult result)
    {
        var userId = _services.RequireUserId();
        if (result.Kind == SearchKinds.Notification)
        {
            if (_services.Search.FindNotification(userId, result.Id) is not { } notification)
                return false;
            OpenNotification(notification);
            return true;
        }

        // The same way in as the sidebar: permissions and unsaved settings are checked there. It refuses silently.
        _services.RequireScreen(result.Screen);
        if (_activeKey != result.Screen)
            NavigateTo(result.Screen);
        if (_activeKey != result.Screen)
            return true;

        var id = result.Id;
        var section = SearchCatalog.Find(id)?.Section ?? -1;
        if (result.Kind == SearchKinds.Action)
            return SearchCatalog.Find(id) is { } action && RunSearchAction(action);
        switch (_screens[result.Screen])
        {
            case PurchasesControl purchases when section >= 0:
                purchases.ShowTab(section);
                return true;
            case InventoryControl inventory when result.Kind == SearchKinds.Batch:
                return _services.Search.FindBatchMedicine(userId, id) is { } medicineId && inventory.ShowMedicine(medicineId, id);
            case InventoryControl inventory when result.Kind == SearchKinds.Medicine:
                return inventory.ShowMedicine(id);
            case PosControl pos when result.Kind == SearchKinds.Medicine:
                pos.ShowInQuickSearch(_services.Medicines.GetById(id)?.Code is { Length: > 0 } code ? code : result.Title);
                return true;
            case CustomersControl customers when result.Kind == SearchKinds.Customer:
                return customers.OpenCustomer(id);
            case CustomersControl customers when result.Kind == SearchKinds.CustomerPayment:
                return _services.Search.FindPaymentParty(userId, result.Kind, id) is { } customerId && customers.OpenCustomer(customerId);
            case CustomerDebtCollectionControl debts when result.Kind == SearchKinds.Customer:
                return debts.ShowCustomer(id);
            case SuppliersControl suppliers when result.Kind == SearchKinds.Supplier:
                return suppliers.OpenSupplier(id);
            case SuppliersControl suppliers when result.Kind == SearchKinds.SupplierPayment:
                return _services.Search.FindPaymentParty(userId, result.Kind, id) is { } supplierId && suppliers.OpenSupplier(supplierId);
            case SalesHistoryPanel sales when result.Kind == SearchKinds.Sale:
                sales.OpenInvoice(id);
                return true;
            case PurchasesControl purchases when result.Kind == SearchKinds.Purchase:
                purchases.OpenPurchase(id);
                return true;
            case SupplierReturnControl purchases when result.Kind == SearchKinds.Purchase:
                purchases.OpenPurchase(id);
                return true;
            case ReturnsLogControl returns when result.Kind == SearchKinds.Return:
                returns.OpenReturn(id);
                return true;
            case CashboxControl when result.Kind == SearchKinds.Voucher:
                return ShowRecordFields(result, "تفاصيل السند");
            case AccountingControl accounting when result.Kind == SearchKinds.FinancialAccount:
                return accounting.ShowAccount(id);
            case AccountingControl accounting when result.Kind == SearchKinds.Transfer:
                accounting.ShowTab(AccountingControl.TransfersTab);
                return ShowRecordFields(result, "تفاصيل التحويل");
            case AccountingControl accounting when result.Kind == SearchKinds.JournalEntry:
                accounting.ShowTab(AccountingControl.LedgerTab);
                return ShowRecordFields(result, "تفاصيل القيد");
            case AccountingControl accounting when result.Kind == SearchKinds.Report:
                accounting.ShowReport(section);
                return true;
            case AccountingControl accounting when section >= 0:
                accounting.ShowTab(section);
                return true;
            case ReportsControl reports when result.Kind == SearchKinds.Report:
                reports.ShowReport(section);
                return true;
            case InventoryReportsControl reports when result.Kind == SearchKinds.Report:
                reports.ShowReport(section);
                return true;
            case SettingsControl settings when section >= 0:
                settings.ShowTab(section);
                return true;
            case InventoryCountControl counts when result.Kind == SearchKinds.InventoryCount:
                return counts.ShowSession(id);
            case UsersControl users when result.Kind == SearchKinds.User:
                return users.ShowUser(id);
            default:
                return true;
        }
    }

    /// <summary>Presses the button of the screen itself, so its own checks and messages apply.</summary>
    private bool RunSearchAction(SearchDestination action)
    {
        if (!GlobalSearchRules.CanSee(_services.CurrentUser, action))
            throw new UnauthorizedAccessException(AccessPolicy.DeniedMessage);
        var screen = _screens[action.Screen];
        if (action.Section >= 0)
        {
            switch (screen)
            {
                case AccountingControl accounting: accounting.ShowTab(action.Section); break;
                case SettingsControl settings: settings.ShowTab(action.Section); break;
                case PurchasesControl purchases: purchases.ShowTab(action.Section); break;
            }
        }
        if (action.Button is null)
            return true;

        var button = FindButton(screen, action.Button);
        if (button is not { Enabled: true })
            throw new InvalidOperationException($"«{action.Title}» غير متاحة الآن.");
        if (SearchActionForTests is not null)
            SearchActionForTests(button);
        else
            button.PerformClick();
        return true;
    }

    private static KryptonButton? FindButton(Control parent, string text)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is KryptonButton button && button.Text.Trim('\u200F') == text)
                return button;
            if (FindButton(child, text) is { } inside)
                return inside;
        }
        return null;
    }

    /// <summary>Set by tests instead of the click, which would open a dialog and wait.</summary>
    public Action<KryptonButton>? SearchActionForTests;

    /// <summary>Vouchers, transfers and journal entries have no window of their own, and their screens list one period.</summary>
    private bool ShowRecordFields(GlobalSearchResult result, string title) => ShowRecordFields(result.Kind, result.Id, title);

    private bool ShowRecordFields(string kind, string id, string title)
    {
        var fields = _services.Search.DescribeRecord(_services.RequireUserId(), kind, id, _services.CurrentSettings.CurrencySymbol);
        if (fields.Count == 0)
            return false;
        using var dialog = new GridRowDetailDialog(fields.Select(f => new GridField(f.Header, f.Value)).ToList()) { Text = title };
        dialog.ShowDialog(this);
        return true;
    }

    public GlobalSearchForm OpenSearchForTests()
    {
        ShowSearch();
        return _searchForm!;
    }

    public void OpenSearchResultForTests(GlobalSearchResult result) => OpenSearchResult(result);
    public string ActiveScreenForTests => _activeKey;
    public UserControl ScreenForTests => _screens[_activeKey];
    public bool PressShortcutForTests(Keys keys)
    {
        var message = new Message();
        return ProcessCmdKey(ref message, keys);
    }
}
