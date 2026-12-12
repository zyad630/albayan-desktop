namespace CenterManagmentSystem.Generic;

public class LoginSuccessMessage { }
public class ActivationSuccessMessage { }

public class NavigationMessage
{
    public object ViewModel { get; }
    public string? ActivePage { get; }
    
    public NavigationMessage(object viewModel, string? activePage = null)
    {
        ViewModel = viewModel;
        ActivePage = activePage;
    }
}

public class LogoutMessage { }

// Data Change Messages
public class StudentChangedMessage { }
public class PaymentChangedMessage { }
public class EnrollmentChangedMessage { }
public class ExpenseChangedMessage { }
public class UserChangedMessage { }
public class BranchChangedMessage 
{ 
    public int? BranchId { get; }
    public BranchChangedMessage(int? branchId) => BranchId = branchId;
}
public class PrintingConfigChangedMessage { }

/// <summary>Fired when the app switches between Online (SQL Server) and Offline (SQLite) modes.</summary>
public class ConnectionStateChangedMessage
{
    public bool IsOnline { get; }
    public ConnectionStateChangedMessage(bool isOnline) => IsOnline = isOnline;
}


public class SnackbarMessage
{
    public string Message { get; }
    public string Icon { get; }
    public int DurationMs { get; }

    public SnackbarMessage(string message, string icon = "ℹ️", int durationMs = 3000)
    {
        Message = message;
        Icon = icon;
        DurationMs = durationMs;
    }
}

public class ClockSkewDetectedMessage
{
    public TimeSpan Difference { get; }
    public ClockSkewDetectedMessage(TimeSpan difference) => Difference = difference;
}
