namespace CenterManagmentSystem.Models;

public interface IBranchScoped
{
    int BranchId { get; set; }
}

public interface IUserStamped
{
    int? UserId { get; set; }
}

public interface IDateStamped
{
    DateTime RegistrationDate { get; set; }
}

public interface IConcurrencyAware
{
    byte[] RowVersion { get; set; }
}
