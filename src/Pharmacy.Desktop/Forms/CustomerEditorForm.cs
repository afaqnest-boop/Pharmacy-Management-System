using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CustomerEditorForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly Customer? _existing;
    private readonly KryptonTextBox _txtName = new();
    private readonly KryptonTextBox _txtPhone = new();
    private readonly KryptonTextBox _txtAddress = new();
    private readonly KryptonTextBox _txtNotes = new();

    public Customer? SavedCustomer { get; private set; }

    public CustomerEditorForm(AppServices services, Customer? existing = null)
    {
        _services = services;
        _existing = existing;

        Text = existing is null ? "إضافة عميل جديد" : $"تعديل العميل: {existing.Name}";
        Size = new Size(460, 420);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(22, 16, 22, 10) };
        AppTheme.StyleTextBox(_txtName);
        AppTheme.StyleTextBox(_txtPhone);
        AppTheme.StyleTextBox(_txtAddress);
        AppTheme.StyleTextBox(_txtNotes);

        if (existing is not null)
        {
            _txtName.Text = existing.Name;
            _txtPhone.Text = existing.Phone ?? "";
            _txtAddress.Text = existing.Address ?? "";
            _txtNotes.Text = existing.Notes ?? "";
        }

        AddRow(body, "اسم العميل *", _txtName);
        AddRow(body, "رقم الهاتف (اختياري)", _txtPhone);
        AddRow(body, "العنوان (اختياري)", _txtAddress);
        AddRow(body, "ملاحظات (اختياري)", _txtNotes);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 60, BackColor = Color.White, Padding = new Padding(22, 10, 22, 10) };
        var btnSave = new KryptonButton { Text = "حفظ", Dock = DockStyle.Right, Width = 130 };
        AppTheme.StylePrimaryButton(btnSave, 10f);
        btnSave.Click += (_, _) => Save();
        var btnCancel = new KryptonButton { Text = "إلغاء", Dock = DockStyle.Left, Width = 100 };
        AppTheme.StyleSecondaryButton(btnCancel, 10f);
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        footer.Controls.Add(btnCancel);
        footer.Controls.Add(btnSave);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        AcceptButton = btnSave;
        CancelButton = btnCancel;
    }

    private static void AddRow(Panel parent, string label, Control ctrl)
    {
        var p = new Panel { Dock = DockStyle.Top, Height = 64, Padding = new Padding(0, 2, 0, 4) };
        ctrl.Dock = DockStyle.Top;
        p.Controls.Add(ctrl);
        p.Controls.Add(new Label
        {
            Text = label,
            Font = AppTheme.FontBold(9.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 22,
            TextAlign = ContentAlignment.MiddleRight
        });
        parent.Controls.Add(p);
        p.BringToFront();
    }

    private void Save()
    {
        try
        {
            var cust = _existing ?? new Customer();
            cust.Name = _txtName.Text.Trim();
            cust.Phone = string.IsNullOrWhiteSpace(_txtPhone.Text) ? null : _txtPhone.Text.Trim();
            cust.Address = string.IsNullOrWhiteSpace(_txtAddress.Text) ? null : _txtAddress.Text.Trim();
            cust.Notes = string.IsNullOrWhiteSpace(_txtNotes.Text) ? null : _txtNotes.Text.Trim();
            SavedCustomer = _services.CustomerAccounts.RegisterOrUpdate(cust);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            KryptonMessageBox.Show(this, ex.Message, "تعذر حفظ العميل",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
        }
    }
}
