using System.Windows;

namespace DriveChat.App;

public partial class DeleteDialog : Window
{
    private DeleteDialog() => InitializeComponent();

    public static bool Confirm(Window owner) => new DeleteDialog { Owner = owner }.ShowDialog() == true;

    private void Delete_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
