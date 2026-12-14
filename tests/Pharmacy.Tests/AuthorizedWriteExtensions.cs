using Pharmacy.Core.Entities;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

internal static class AuthorizedWriteExtensions
{
    public static Medicine AsAdmin(this MedicineRegistrationService service, TestDatabaseFixture fx, Medicine medicine) =>
        service.RegisterOrUpdate(medicine, fx.Admin.Id);

    public static Customer AsAdmin(this CustomerAccountService service, TestDatabaseFixture fx, Customer customer) =>
        service.RegisterOrUpdate(customer, fx.Admin.Id);
}
