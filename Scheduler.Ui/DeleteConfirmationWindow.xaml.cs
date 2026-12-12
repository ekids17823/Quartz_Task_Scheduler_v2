using System.Windows;

namespace Scheduler.Ui;

public partial class DeleteConfirmationWindow : Window
{
    internal DeleteConfirmationWindow(string title, string message)
    {
        InitializeComponent();
        Title = title;
        Message.Text = message;
    }

    private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
