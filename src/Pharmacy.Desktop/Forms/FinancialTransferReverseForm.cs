using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Reverses a posted transfer with a mandatory reason; the original stays in the history.</summary>
public sealed class FinancialTransferReverseForm : KryptonForm
{
    private readonly KryptonTextBox _txtReason = new();
    private readonly Label _lblSummary = new();
    private readonly Label _lblError = new();
    private readonly KryptonButton _btnSave = new() { Text = "تنفيذ العكس" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };

    private readonly FinancialTransfer _transfer;
    private readonly string _currency;
    private readonly string _actingUserId;
    private readonly Func<FinancialTransferReverseRequest, FinancialTransfer> _reverse;

    public string ClientRequestId { get; } = Guid.NewGuid().ToString("D");
    public FinancialTransfer? Result { get; private set; }
    public int SubmitCount { get; private set; }
    public bool CanSubmit => _btnSave.Enabled;
    public string SummaryText => _lblSummary.Text.TrimStart('\u200F');
    public string ErrorText => _lblError.Text.TrimStart('\u200F');

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Reason { get => _txtReason.Text; set => _txtReason.Text = value; }

    public FinancialTransferReverseForm(
        FinancialTransfer transfer,
        string currency,
        string actingUserId,
        Func<FinancialTransferReverseRequest, FinancialTransfer> reverse)
    {
        _transfer = transfer;
        _currency = currency;
        _actingUserId = actingUserId;
        _reverse = reverse;

        Text = "عكس تحويل";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        AppTheme.StyleTextBox(_txtReason, 10.5f);
        _txtReason.RightToLeft = RightToLeft.Yes;
        _txtReason.Multiline = true;
        _txtReason.Height = 80;
        _txtReason.Dock = DockStyle.Fill;
        _txtReason.MaxLength = FinancialTransferRules.MaxReasonLength;
        _txtReason.TextChanged += (_, _) => _btnSave.Enabled = _txtReason.Text.Trim().Length > 0;

        var amount = FinancialTransfersPanel.Amount(transfer, currency);
        _lblSummary.Text = "\u200F" + string.Join(Environment.NewLine,
            $"التحويل: {transfer.TransferNumber} بتاريخ {transfer.BusinessDate}",
            $"من: {transfer.FromAccountName}",
            $"إلى: {transfer.ToAccountName}",
            $"المبلغ: {amount}",
            string.Empty,
            "سيُنشأ قيد عكسي بتاريخ اليوم يعيد المبلغ إلى الحساب المصدر:",
            FinancialTransferRules.DescribeEntry(transfer.ToAccountName, transfer.FromAccountName, transfer.AmountMinor, currency),
            "يبقى التحويل الأصلي وقيده في السجل دون تعديل.");

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            BackColor = Color.White,
            Padding = new Padding(20, 14, 20, 8),
            RightToLeft = RightToLeft.No,
            AutoScroll = true
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        void Add(Control c)
        {
            body.RowCount++;
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.Controls.Add(c, 0, body.RowCount - 1);
        }

        Add(FinancialTransferForm.Note(_lblSummary, AppTheme.TextPrimary, 10.5f));
        Add(FinancialTransferForm.Note(new Label { Text = "\u200Fسبب العكس (إلزامي):" }, AppTheme.TextMuted, 10.5f));
        Add(_txtReason);
        Add(FinancialTransferForm.Note(_lblError, AppTheme.Danger, 10f));

        AppTheme.StylePrimaryButton(_btnSave, 10.5f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10.5f);
        _btnSave.Enabled = false;
        _btnSave.Click += (_, _) => Submit(askConfirmation: true);
        _btnCancel.DialogResult = DialogResult.Cancel;

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 60,
            BackColor = Color.White,
            Padding = new Padding(20, 8, 20, 12),
            RightToLeft = RightToLeft.No
        };
        _btnCancel.Size = new Size(120, 40);
        _btnCancel.Location = new Point(footer.Padding.Left, footer.Padding.Top);
        _btnSave.Size = new Size(160, 40);
        _btnSave.Location = new Point(footer.Padding.Left + 130, footer.Padding.Top);
        footer.Controls.Add(_btnCancel);
        footer.Controls.Add(_btnSave);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        CancelButton = _btnCancel;
        AcceptButton = null;

        ClientSize = new Size(620, 460);
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            _txtReason.Focus();
        };
    }

    public bool Submit(bool askConfirmation)
    {
        _lblError.Text = string.Empty;
        var request = new FinancialTransferReverseRequest
        {
            TransferId = _transfer.Id,
            Reason = _txtReason.Text,
            ClientRequestId = ClientRequestId,
            ActingUserId = _actingUserId
        };
        try
        {
            FinancialTransferRules.Validate(request);
        }
        catch (ArgumentException ex)
        {
            ShowError(ex.Message);
            return false;
        }

        if (askConfirmation)
        {
            var answer = AppTheme.ShowRtlMessage(this,
                $"عكس التحويل {_transfer.TransferNumber} بمبلغ {FinancialTransfersPanel.Amount(_transfer, _currency)}؟",
                "تأكيد العكس", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
                return false;
        }

        try
        {
            SubmitCount++;
            Result = _reverse(request);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            ShowError(ex.Message);
            return false;
        }

        DialogResult = DialogResult.OK;
        Close();
        return true;
    }

    private void ShowError(string message) => _lblError.Text = "\u200F" + message;
}
