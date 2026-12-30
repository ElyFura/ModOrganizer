using System.Windows;
using ModOrganizer.App.Services;

namespace ModOrganizer.App.Views;

public partial class LoginWindow : Window
{
    private readonly PostgresAuth _auth;

    public bool SignedIn { get; private set; }

    public LoginWindow(PostgresAuth auth)
    {
        InitializeComponent();
        _auth = auth;

        ServerText.Text = "Server: " + auth.ServerLabel;
        StaySignedInBox.IsChecked = auth.StaySignedIn;
        ApplySavedAccount(auth.SavedUser);
    }

    /// <summary>
    /// With a remembered account the user box is replaced by a read-only chip, so the
    /// only thing left to type is the password.
    /// </summary>
    private void ApplySavedAccount(string? user)
    {
        var hasSaved = !string.IsNullOrWhiteSpace(user);

        SavedAccountPanel.Visibility = hasSaved ? Visibility.Visible : Visibility.Collapsed;
        UserPanel.Visibility = hasSaved ? Visibility.Collapsed : Visibility.Visible;

        if (hasSaved)
        {
            SavedUserText.Text = user;
            UserBox.Text = user;
            Loaded += (_, _) => PasswordBox.Focus();
        }
        else
        {
            UserBox.Text = "";
            Loaded += (_, _) => UserBox.Focus();
        }
    }

    /// <summary>"Anderer Benutzer": drop the remembered account and ask for a name again.</summary>
    private void SwitchUser_Click(object sender, RoutedEventArgs e)
    {
        _auth.ForgetSavedUser();
        ApplySavedAccount(null);
        PasswordBox.Password = "";
        ErrorText.Text = "";
        UserBox.Focus();
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";

        var user = UserBox.Text.Trim();
        var password = PasswordBox.Password;

        if (string.IsNullOrWhiteSpace(user))
        {
            ErrorText.Text = "Benutzername ist erforderlich.";
            UserBox.Focus();
            return;
        }
        if (string.IsNullOrWhiteSpace(password))
        {
            ErrorText.Text = "Passwort ist erforderlich.";
            PasswordBox.Focus();
            return;
        }

        IsEnabled = false;
        SignInButton.Content = "Melde an…";
        try
        {
            var error = await _auth.SignInAsync(user, password, StaySignedInBox.IsChecked == true);
            if (error is null)
            {
                SignedIn = true;
                DialogResult = true;
                Close();
                return;
            }

            ErrorText.Text = error;
            PasswordBox.Password = "";
            PasswordBox.Focus();
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
        }
        finally
        {
            IsEnabled = true;
            SignInButton.Content = "Anmelden";
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
