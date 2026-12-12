using System.Windows.Controls;
using CenterManagmentSystem.ViewModels;

namespace CenterManagmentSystem.Views;

public partial class BranchAuditView : UserControl
{
    public BranchAuditView()
    {
        InitializeComponent();
        
        Loaded += async (s, e) =>
        {
            if (DataContext is BranchAuditViewModel vm)
            {
                await vm.InitializeAsync();
            }
        };
    }
}
