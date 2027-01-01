using Krypton.Toolkit;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Security;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Forms;

/// <summary>A manager signs at the till for one discount above the limit. The cashier stays the signed-in user.</summary>
public sealed class DiscountApprovalForm : FieldsForm
{
    private readonly AppServices _services;
    private readonly KryptonTextBox _username;
    private readonly KryptonTextBox _password;

    public string? ApproverId { get; private set; }

    public DiscountApprovalForm(AppServices services, string rule, string discount)
        : this(services, rule, discount, new Submitter())
    {
    }

    private DiscountApprovalForm(AppServices services, string rule, string discount, Submitter submitter)
        : base("موافقة المدير على الخصم", "موافقة", () => submitter.Run())
    {
        _services = services;
        submitter.Run = Approve;
        AddNote(discount, strong: true);
        AddNote(rule);
        _username = AddText("اسم مستخدم المدير أو مساعده");
        _password = AddText("كلمة المرور");
        _password.UseSystemPasswordChar = true;
        _password.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            Submit(ask: false);
        };
    }

    public void FillForTests(string username, string password) => (_username.Text, _password.Text) = (username, password);

    private void Approve()
    {
        var user = _services.Users.Authenticate(_username.Text, _password.Text);
        if (user is null)
        {
            _services.UserActivity.LogFailedLogin(_username.Text);
            _password.Text = "";
            throw new InvalidOperationException("اسم المستخدم أو كلمة المرور غير صحيحة.");
        }
        if (!OperationAuthorization.IsAllowed(user, PharmacyOperation.SaleDiscountApprove))
            throw new InvalidOperationException(SaleAlertRules.DiscountApproverInvalidMessage);
        ApproverId = user.Id;
    }

    /// <summary>The base constructor takes the action before this form has its fields.</summary>
    private sealed class Submitter
    {
        public Action Run { get; set; } = () => { };
    }
}
