using System.Windows;
using System.Reflection;
using System.Collections.Generic;
using System.Linq;

public interface IDialogService
{
    void ShowError(string message, string title = "خطأ");
    void ShowWarning(string message, string title = "تنبيه");
    void ShowInfo(string message, string title = "معلومة");
    bool Confirm(string message, string title = "تأكيد");
    string? AskForInput(string message, string title = "إدخال", string defaultValue = "");
    T? AskForSelection<T>(string message, string title, Dictionary<string, T> options);
    void ShowDialog(object viewModel);
    void ShowDialog<T>(System.Action? onClosed = null) where T : class;
}

public class DialogService : IDialogService
{
    public string? AskForInput(string message, string title = "إدخال", string defaultValue = "")
    {
        // ... existing ... (keeping existing logic, just showing context for replacement if contiguous, but I'll use separate block if cleaner)
        // I will replace the whole method block + add new method to be safe.
        // Simple WPF Input Dialog
        var window = new Window
        {
            Title = title,
            Width = 400,
            Height = 180,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            WindowStyle = WindowStyle.ToolWindow,
            ResizeMode = ResizeMode.NoResize,
            Background = System.Windows.Media.Brushes.WhiteSmoke
        };

        var stack = new System.Windows.Controls.StackPanel { Margin = new Thickness(20) };
        stack.Children.Add(new System.Windows.Controls.TextBlock { Text = message, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap });
        
        var txtInput = new System.Windows.Controls.TextBox { Text = defaultValue, Padding = new Thickness(5) };
        stack.Children.Add(txtInput);

        var btnPanel = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        
        var btnOk = new System.Windows.Controls.Button { Content = "موافق", Width = 80, Margin = new Thickness(10, 0, 0, 0), IsDefault = true };
        var btnCancel = new System.Windows.Controls.Button { Content = "إلغاء", Width = 80, IsCancel = true };

        btnOk.Click += (s, e) => { window.DialogResult = true; window.Close(); };
        btnCancel.Click += (s, e) => { window.DialogResult = false; window.Close(); };

        btnPanel.Children.Add(btnOk);
        btnPanel.Children.Add(btnCancel);
        stack.Children.Add(btnPanel);

        window.Content = stack;
        
        if (window.ShowDialog() == true)
        {
            return txtInput.Text;
        }
        return null;
    }

    public T? AskForSelection<T>(string message, string title, Dictionary<string, T> options)
    {
        var window = new Window
        {
            Title = title,
            Width = 400,
            Height = 220, // Taller for buttons
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            WindowStyle = WindowStyle.ToolWindow,
            ResizeMode = ResizeMode.NoResize,
            Background = System.Windows.Media.Brushes.WhiteSmoke
        };

        var stack = new System.Windows.Controls.StackPanel { Margin = new Thickness(20) };
        stack.Children.Add(new System.Windows.Controls.TextBlock { Text = message, Margin = new Thickness(0, 0, 0, 15), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
        
        T? selectedValue = default;

        foreach (var option in options)
        {
            var btn = new System.Windows.Controls.Button 
            { 
                Content = option.Key, 
                Margin = new Thickness(0, 0, 0, 10), 
                Padding = new Thickness(10),
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            btn.Click += (s, e) => 
            { 
                selectedValue = option.Value; 
                window.DialogResult = true; 
                window.Close(); 
            };
            stack.Children.Add(btn);
        }
        
        var btnCancel = new System.Windows.Controls.Button { Content = "إلغاء", HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(15,5,15,5), Margin = new Thickness(0,10,0,0), IsCancel = true };
        btnCancel.Click += (s, e) => { window.DialogResult = false; window.Close(); };
        stack.Children.Add(btnCancel);

        window.Content = stack;
        window.SizeToContent = SizeToContent.Height; // Auto height

        if (window.ShowDialog() == true)
        {
            return selectedValue;
        }
        return default;
    }


    public void ShowError(string message, string title = "خطأ")
    {
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
    }

    public void ShowWarning(string message, string title = "تنبيه")
    {
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
    }

    public void ShowInfo(string message, string title = "معلومة")
    {
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
    }

    public bool Confirm(string message, string title = "تأكيد")
    {
        return MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading) == MessageBoxResult.Yes;
    }


    private static readonly Dictionary<Type, Type> _viewCache = new();

    public void ShowDialog<T>(System.Action? onClosed = null) where T : class
    {
        var services = CenterManagmentSystem.App.Current.Services;
        var viewModel = services.GetService(typeof(T));
        if (viewModel != null)
        {
            ShowDialog(viewModel);
            onClosed?.Invoke();
        }
    }

    public void ShowDialog(object viewModel)
    {
        var vmType = viewModel.GetType();

        if (!_viewCache.TryGetValue(vmType, out var viewType))
        {
            // Robust Strategy: Scan for type name match in Views namespace
            var viewSuffixes = new[] { "View", "Dialog" };
            var assembly = Assembly.GetExecutingAssembly();
            
            foreach (var suffix in viewSuffixes)
            {
                var viewName = vmType.Name.Replace("ViewModel", suffix);
                
                // Priority 1: Exact match in Views namespace
                viewType = assembly.GetTypes()
                    .FirstOrDefault(t => t.Name == viewName && t.Namespace?.EndsWith("Views") == true);
                
                // Priority 2: Exact match anywhere (fallback)
                if (viewType == null)
                {
                    viewType = assembly.GetTypes().FirstOrDefault(t => t.Name == viewName);
                }

                if (viewType != null)
                {
                    _viewCache[vmType] = viewType;
                    break;
                }
            }
        }

        if (viewType == null)
        {
            // Try to find ANY view ending with View or Dialog if strict replacement failed
            MessageBox.Show($"Could not find View or Dialog for {vmType.Name}. Expected class named '{vmType.Name.Replace("ViewModel", "View")}' or '{vmType.Name.Replace("ViewModel", "Dialog")}'");
            return;
        }

        if (Activator.CreateInstance(viewType) is Window window)
        {
            window.DataContext = viewModel;
            if (Application.Current?.MainWindow != null && Application.Current.MainWindow != window)
            {
                window.Owner = Application.Current.MainWindow;
            }
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

            // Link CloseAction if property exists
            try
            {
                var closeProp = viewModel.GetType().GetProperty("CloseAction");
                if (closeProp != null)
                {
                    if (closeProp.PropertyType == typeof(Action))
                    {
                        closeProp.SetValue(viewModel, new Action(() => window.Close()));
                    }
                    else if (closeProp.PropertyType == typeof(Action<bool>))
                    {
                        closeProp.SetValue(viewModel, new Action<bool>((result) => 
                        {
                            window.DialogResult = result;
                            window.Close();
                        }));
                    }
                }
            }
            catch { }

            window.ShowDialog();
        }
        else if (Activator.CreateInstance(viewType) is System.Windows.Controls.UserControl uc)
        {
            var win = new Window
            {
                Content = uc,
                DataContext = viewModel,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                WindowStyle = WindowStyle.ToolWindow,
                Title = (viewModel as dynamic).Title ?? "Dialog",
                Owner = Application.Current.MainWindow
            };

            // Link CloseAction if property exists
            try
            {
                var closeProp = viewModel.GetType().GetProperty("CloseAction");
                if (closeProp != null)
                {
                    if (closeProp.PropertyType == typeof(Action))
                    {
                        closeProp.SetValue(viewModel, new Action(() => win.Close()));
                    }
                    else if (closeProp.PropertyType == typeof(Action<bool>))
                    {
                        closeProp.SetValue(viewModel, new Action<bool>((result) => 
                        {
                            win.DialogResult = result;
                            win.Close();
                        }));
                    }
                }
            }
            catch { }

            win.ShowDialog();
        }
    }
}
