using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Entry screen for supplier returns: the purchase log, where an invoice opens in the existing detail and return workflow.
/// </summary>
public sealed class SupplierReturnControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly PurchaseLogPanel _log;
    private readonly KryptonButton _btnOpen = new() { Text = "فتح فاتورة المشتريات" };
    private bool _opened;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int PurchaseCount => _log.Count;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedPurchaseId => _log.SelectedPurchaseId;

    public PurchaseLogPanel LogForTests => _log;

    public SupplierReturnControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(12);

        var hint = new Label
        {
            Dock = DockStyle.Top,
            Height = 36,
            Text = "\u200Fاختر فاتورة مشتريات لفتح تفاصيلها وتسجيل مرتجع المورد، أو اعرض «المرتجعة فقط» لمراجعة ما أُرجع",
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No
        };

        AppTheme.StyleSuccessButton(_btnOpen, 10.5f);
        _btnOpen.Dock = DockStyle.Bottom;
        _btnOpen.Height = 44;
        _btnOpen.Click += (_, _) => OpenSelectedPurchase();

        _log = new PurchaseLogPanel(services);
        _log.OpenRequested += OpenPurchase;
        _log.Reloaded += () => _btnOpen.Enabled = _log.Count > 0;

        Controls.Add(_log);
        Controls.Add(_btnOpen);
        Controls.Add(hint);
    }

    public void RefreshData()
    {
        if (_opened)
        {
            _log.Reload();
            return;
        }
        // An old invoice can be returned too, so the first view hides none.
        _opened = true;
        _log.ShowAllPeriods();
    }

    public void SearchForTests(string query) => _log.SearchForTests(query ?? "");

    public void SelectPurchaseForTests(int index) => _log.SelectForTests(index);

    private void OpenSelectedPurchase()
    {
        if ((SelectedPurchaseId ?? _log.FirstPurchaseId) is { Length: > 0 } purchaseId)
            OpenPurchase(purchaseId);
    }

    public void OpenPurchase(string purchaseId)
    {
        using var detail = new PurchaseDetailForm(_services, purchaseId);
        AppTheme.PolishText(detail);
        detail.ShowDialog(FindForm());
        RefreshData();
    }
}
