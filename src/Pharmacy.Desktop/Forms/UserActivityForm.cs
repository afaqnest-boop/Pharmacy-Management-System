using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class UserActivityForm : KryptonForm
{
    private const int PageSize = 10;
    private readonly AppServices _services;
    private readonly User _user;
    private readonly KryptonDataGridView _grid = new();
    private readonly KryptonButton _btnMore = new();
    private readonly KryptonButton _btnClose = new() { Text = "إغلاق" };
    private int _visibleLimit = PageSize;

    public UserActivityForm(AppServices services, User user)
    {
        _services = services;
        _user = user;

        Text = "سجل النشاط";
        Size = new Size(900, 560);
        MinimumSize = new Size(720, 460);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;

        var body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(16),
            RightToLeft = RightToLeft.No
        };

        var intro = new Label
        {
            Text = $"\u200Fآخر العمليات المسجّلة للمستخدم «{user.Username}»",
            Font = AppTheme.FontBold(11f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 34,
            AutoEllipsis = false,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(8, 0, 8, 0)
        };

        _btnMore.Text = "إظهار المزيد";
        _btnMore.Dock = DockStyle.Bottom;
        _btnMore.Height = 44;
        _btnMore.Visible = false;
        AppTheme.StyleSecondaryButton(_btnMore, 10f);
        PolishBarButton(_btnMore, 44, 160);
        _btnMore.Click += (_, _) =>
        {
            _visibleLimit += PageSize;
            Reload();
        };

        AppTheme.StyleDataGrid(_grid);
        _grid.Dock = DockStyle.Fill;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _grid.ScrollBars = ScrollBars.Both;
        _grid.RowTemplate.Height = 40;
        _grid.ShowCellToolTips = true;
        _grid.RightToLeft = RightToLeft.Yes;
        // RTL + MiddleLeft + TextH Near = محاذاة يمين مناسبة للعربية
        ApplyArabicGridAlignment();

        _grid.Columns.Clear();
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "When",
            HeaderText = "الوقت",
            Width = 200,
            MinimumWidth = 190,
            Resizable = DataGridViewTriState.False
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Action",
            HeaderText = "العملية",
            Width = 160,
            MinimumWidth = 140
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Details",
            HeaderText = "التفاصيل",
            MinimumWidth = 240,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Result",
            HeaderText = "النتيجة",
            Width = 110,
            MinimumWidth = 100
        });

        foreach (DataGridViewColumn col in _grid.Columns)
        {
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            col.DefaultCellStyle.Padding = new Padding(10, 4, 10, 4);
        }

        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0)
                return;
            e.CellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            if (e.Value is null)
                return;
            var text = e.Value.ToString() ?? "";
            _grid.Rows[e.RowIndex].Cells[e.ColumnIndex].ToolTipText = text;
        };

        body.Controls.Add(_grid);
        body.Controls.Add(_btnMore);
        body.Controls.Add(intro);

        const int closeH = 46;
        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = closeH + 32,
            Padding = new Padding(16, 14, 16, 14),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };

        AppTheme.StyleSecondaryButton(_btnClose, 10f);
        PolishBarButton(_btnClose, closeH, 128);
        _btnClose.Click += (_, _) => Close();
        footer.Controls.Add(_btnClose);
        footer.Resize += (_, _) =>
        {
            PolishBarButton(_btnClose, closeH, 128);
            _btnClose.Location = new Point(footer.Padding.Left, footer.Padding.Top);
        };

        var shell = AppTheme.ClientHost(this);
        shell.Controls.Add(body);
        shell.Controls.Add(footer);
        CancelButton = _btnClose;

        Load += (_, _) => Reload();
        Shown += (_, _) =>
        {
            PolishBarButton(_btnClose, closeH, 128);
            PolishBarButton(_btnMore, 44, 160);
            _btnClose.Location = new Point(footer.Padding.Left, footer.Padding.Top);
            ApplyArabicGridAlignment();
        };
    }

    private void ApplyArabicGridAlignment()
    {
        _grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.RowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.AlternatingRowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        _grid.StateCommon.DataCell.Content.Padding = new Padding(10, 6, 10, 6);
        _grid.StateCommon.HeaderColumn.Content.Padding = new Padding(10, 6, 10, 6);
    }

    private static void PolishBarButton(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var textW = TextRenderer.MeasureText(
            btn.Text,
            font,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
        var pad = new Padding(20, 8, 20, 8);
        btn.StateCommon.Content.Padding = pad;
        btn.StateNormal.Content.Padding = pad;
        btn.StateTracking.Content.Padding = pad;
        btn.StatePressed.Content.Padding = pad;
        btn.StateCommon.Content.ShortText.Trim = PaletteTextTrim.Character;
        btn.StateNormal.Content.ShortText.Trim = PaletteTextTrim.Character;
        btn.StateTracking.Content.ShortText.Trim = PaletteTextTrim.Character;
        btn.StateCommon.Content.ShortText.TextV = PaletteRelativeAlign.Center;
        btn.StateCommon.Content.ShortText.TextH = PaletteRelativeAlign.Center;

        var width = Math.Max(minWidth, textW + pad.Horizontal + 12);
        if (btn.Dock is DockStyle.Top or DockStyle.Bottom or DockStyle.Fill)
        {
            btn.MinimumSize = new Size(0, height);
            btn.Height = height;
        }
        else
        {
            btn.MinimumSize = new Size(width, height);
            btn.Size = new Size(width, height);
        }
    }

    private void Reload()
    {
        var total = _services.UserActivity.CountForUser(_user.Id);
        var items = _services.UserActivity.GetRecentForUser(_user.Id, _visibleLimit);
        _grid.Rows.Clear();
        foreach (var item in items)
        {
            var when = UtcClock.FormatLocalDateTime(item.OccurredAtUtc);
            var action = ArabicAction(item.Action);
            var details = string.IsNullOrWhiteSpace(item.Details) ? "-" : item.Details;
            var result = item.Result;
            var row = _grid.Rows.Add(when, action, details, result);
            _grid.Rows[row].Cells["When"]!.ToolTipText = when;
            _grid.Rows[row].Cells["Action"]!.ToolTipText = action;
            _grid.Rows[row].Cells["Details"]!.ToolTipText = details;
            _grid.Rows[row].Cells["Result"]!.ToolTipText = result;
        }

        var remaining = Math.Max(0, total - items.Count);
        _btnMore.Visible = remaining > 0;
        if (remaining > 0)
        {
            _btnMore.Text = $"إظهار المزيد ({remaining} متبقية)";
            PolishBarButton(_btnMore, 44, 160);
        }
    }

    private static string ArabicAction(string action) => action switch
    {
        UserActivityActions.Login => "تسجيل الدخول",
        UserActivityActions.SaleCompleted => "إتمام بيع",
        UserActivityActions.SaleVoided => "إلغاء فاتورة",
        UserActivityActions.SaleReturnRecorded => "تسجيل مرتجع",
        UserActivityActions.QuickSaleReturnRecorded => "تسجيل مرتجع سريع",
        UserActivityActions.CustomerPaymentRecorded => "تحصيل دفعة من العميل",
        UserActivityActions.SupplierOpeningBalanceRecorded => "تسجيل رصيد افتتاحي لمورد",
        UserActivityActions.PurchaseReturnRecorded => "تسجيل مرتجع مشتريات",
        UserActivityActions.UserCreated => "إضافة مستخدم",
        UserActivityActions.UserUpdated => "تعديل مستخدم",
        UserActivityActions.PasswordChanged => "تغيير كلمة المرور",
        UserActivityActions.UserActivated => "تفعيل مستخدم",
        UserActivityActions.UserDeactivated => "تعطيل مستخدم",
        _ => action
    };
}
