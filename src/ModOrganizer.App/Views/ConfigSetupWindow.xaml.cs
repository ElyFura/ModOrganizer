using System.Windows;
using ModOrganizer.App.Services;
using Npgsql;

namespace ModOrganizer.App.Views;

public partial class ConfigSetupWindow : Window
{
    private readonly AppConfig _cfg;

    public ConfigSetupWindow(AppConfig cfg)
    {
        InitializeComponent();
        _cfg = cfg;
        ConnBox.Text = cfg.Postgres.ConnectionString;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        var text = ConnBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(text))
        {
            ErrorText.Text = "Die Verbindungszeichenfolge ist Pflicht.";
            return;
        }

        try
        {
            var b = new NpgsqlConnectionStringBuilder(text);
            if (string.IsNullOrWhiteSpace(b.Host))
            {
                ErrorText.Text = "Host fehlt, z. B. Host=mods.example.de";
                return;
            }
        }
        catch (ArgumentException ex)
        {
            ErrorText.Text = "Die Verbindungszeichenfolge ist ungültig: " + ex.Message;
            return;
        }

        _cfg.Postgres.ConnectionString = text;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
