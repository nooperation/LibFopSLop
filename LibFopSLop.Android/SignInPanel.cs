using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>The sign-in form, over the shared <see cref="LoginViewModel"/>.</summary>
internal sealed class SignInPanel : ScrollViewer
{
    private const int MostPlaces = 8;

    private readonly LoginViewModel _login;
    private readonly CardStack _cards;
    private readonly StackPanel _accounts = new();
    private readonly StackPanel _fields = new() { Spacing = 10 };
    private readonly Decorator _connect = new();
    private readonly TextBox? _name;
    private readonly TextBox? _password;
    private readonly Button? _reveal;
    private bool _isTyping;

    public SignInPanel(MainViewModel viewModel, CardStack cards)
    {
        Background = PhoneStyle.Page;
        var login = _login = viewModel.Login;
        _cards = cards;
        DataContext = login;
        var form = new StackPanel { Spacing = 10, Margin = new Thickness(24, 32), MaxWidth = 440 };
        form.Children.Add(PhoneStyle.Text("FopSLop Viewer", size: 26, isBold: true));
        form.Children.Add(PhoneStyle.Text("Sign in to Second Life", PhoneStyle.Quiet));

        form.Children.Add(_accounts);
        form.Children.Add(_fields);

        var name = Box("Account name", nameof(LoginViewModel.AccountName));
        TextInputOptions.SetAutoCapitalization(name, false);
        TextInputOptions.SetShowSuggestions(name, false);
        TextInputOptions.SetReturnKeyType(name, TextInputReturnKeyType.Next);
        name.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _password?.Focus();
            }
        };
        _name = name;
        _fields.Children.Add(name);
        var password = _password = Box("Password", nameof(LoginViewModel.Password));
        password.PasswordChar = '•';
        TextInputOptions.SetReturnKeyType(password, TextInputReturnKeyType.Go);
        var reveal = PhoneStyle.IconButton(PhoneIcons.Eye, "Show the password", static () => { });
        reveal.Focusable = false;
        _reveal = reveal;
        reveal.Click += (_, _) =>
        {
            password.RevealPassword = password.RevealPassword == false;
            AutomationProperties.SetName(reveal, password.RevealPassword ? "Hide the password" : "Show the password");
        };
        password.InnerRightContent = reveal;
        TextInputOptions.SetContentType(password, TextInputContentType.Password);
        TextInputOptions.SetIsSensitive(password, true);
        password.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && login.ConnectCommand.CanExecute(null))
            {
                e.Handled = true;
                login.ConnectCommand.Execute(null);
            }
        };
        _fields.Children.Add(password);
        _fields.Children.Add(Check("Remember the account", nameof(LoginViewModel.RememberAccount)));
        var remember = Check("Remember the password", nameof(LoginViewModel.RememberPassword));
        remember.IsVisible = login.CanRememberPassword;
        _fields.Children.Add(remember);
        form.Children.Add(StartRow(login, cards));

        var trouble = PhoneStyle.Text(brush: PhoneStyle.Trouble);
        // What the grid says to a wrong password fills half the screen, and speaks of a Caps Lock key
        void ShowTrouble() => trouble.Text = login.IsWrongPassword ? "The account name or the password is not right." : login.ErrorMessage;
        trouble.Bind(IsVisibleProperty, new Binding(nameof(LoginViewModel.HasError)));
        AutomationProperties.SetLiveSetting(trouble, AutomationLiveSetting.Assertive);
        form.Children.Add(trouble);

        var connect = PhoneStyle.Button("Sign in", static () => { }, isMain: true);
        connect.Command = login.ConnectCommand;
        connect.Bind(IsVisibleProperty, new Binding(nameof(LoginViewModel.IsIdle)));
        _connect.Child = connect;
        form.Children.Add(_connect);

        var working = PhoneStyle.WorkingBar(viewModel, nameof(MainViewModel.IsConnecting));
        working.Margin = new Thickness(0, 8);
        form.Children.Add(working);

        // A sign-in that did not come from the form, such as the one after a lost connection, is told by the status
        var status = PhoneStyle.Text(brush: PhoneStyle.Quiet);
        status.Bind(TextBlock.TextProperty, new Binding(nameof(MainViewModel.StatusDetail)) { Source = viewModel });
        void ShowStatus() => status.IsVisible = login.HasError == false && viewModel.StatusDetail != MainViewModel.ReadyText;
        void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.StatusDetail))
            {
                ShowStatus();
            }
        }

        form.Children.Add(status);
        var again = PhoneStyle.Text();
        again.Bind(TextBlock.TextProperty, new Binding(nameof(MainViewModel.ReconnectText)) { Source = viewModel });
        again.Bind(IsVisibleProperty, new Binding(nameof(MainViewModel.IsReconnecting)) { Source = viewModel });
        form.Children.Add(again);
        var stop = PhoneStyle.Button("Stop trying", viewModel.StopReconnecting);
        stop.Bind(IsVisibleProperty, new Binding(nameof(MainViewModel.IsReconnecting)) { Source = viewModel });
        form.Children.Add(stop);
        var cancel = PhoneStyle.Button("Cancel", static () => { });
        cancel.Command = login.CancelCommand;
        cancel.Bind(IsVisibleProperty, new Binding(nameof(LoginViewModel.IsBusy)));
        form.Children.Add(cancel);
        Content = form;
        void ShowBusy()
        {
            _accounts.IsEnabled = _fields.IsEnabled = login.IsBusy == false;
            reveal.IsVisible = login.IsBusy == false;
        }

        void OnAccountsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Dispatcher.UIThread.Post(Fill);
        void OnLoginChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(LoginViewModel.IsBusy))
            {
                ShowBusy();
            }
            else if (e.PropertyName is nameof(LoginViewModel.ErrorMessage) or nameof(LoginViewModel.IsWrongPassword))
            {
                ShowTrouble();
                ShowStatus();
                if (login.IsWrongPassword && _isTyping == false && login.HasSavedAccounts)
                {
                    Dispatcher.UIThread.Post(CorrectPassword);
                }
            }
        }

        // The view model outlives the screen: an old form would stay in memory with it, and go on emptying the password box
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged += OnViewModelChanged;
            login.SavedAccounts.CollectionChanged += OnAccountsChanged;
            login.PropertyChanged += OnLoginChanged;
            ShowBusy();
            ShowTrouble();
            ShowStatus();
            Fill();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged -= OnViewModelChanged;
            login.SavedAccounts.CollectionChanged -= OnAccountsChanged;
            login.PropertyChanged -= OnLoginChanged;
        };
        ShowStatus();
        Fill();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible)
        {
            // After signing out it begins with the accounts again
            _isTyping = false;
            Fill();
        }
    }

    /// <summary>From the form back to the saved accounts.</summary>
    public bool GoBack()
    {
        if (_isTyping == false || _login.HasSavedAccounts == false || _login.IsBusy)
        {
            return false;
        }

        _isTyping = false;
        _login.BeginTyping(_login.SavedAccounts[0]);
        Fill();
        return true;
    }

    /// <summary>The saved accounts, one tap each, or the form for one that is not saved.</summary>
    private void Fill()
    {
        var isForm = _isTyping || _login.HasSavedAccounts == false;
        _fields.IsVisible = _connect.IsVisible = isForm;
        if (_password is { RevealPassword: true })
        {
            // The next one is not to be seen because this one was
            _password.RevealPassword = false;
            AutomationProperties.SetName(_reveal!, "Show the password");
        }

        _accounts.Children.Clear();
        if (isForm)
        {
            if (_login.HasSavedAccounts)
            {
                _accounts.Children.Add(Wide(PhoneStyle.Row(PhoneIcons.Back, "Saved accounts", string.Empty, () => GoBack())));
            }

            return;
        }

        foreach (var name in _login.SavedAccounts)
        {
            var hasPassword = _login.HasPasswordOf(name);
            var row = PhoneStyle.Row(null, name, hasPassword ? "Tap to sign in" : "Tap to type the password", () =>
            {
                if (hasPassword)
                {
                    _login.SignInTo(name, place: null);
                }
                else
                {
                    Type(name);
                }
            });
            var picture = PersonMenu.Picture(name[..1].ToUpperInvariant(), PhoneStyle.Accent, null);
            DockPanel.SetDock(picture, Dock.Left);
            ((DockPanel)row.Content!).Children.Insert(0, picture);
            var more = PhoneStyle.IconButton(PhoneIcons.More, $"More for {name}", () => ShowMore(name));
            more.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(more, Dock.Right);
            var line = new DockPanel();
            line.Children.Add(more);
            line.Children.Add(row);
            _accounts.Children.Add(Wide(line));
        }

        _accounts.Children.Add(Wide(PhoneStyle.Row(PhoneIcons.AddPerson, "Another account", string.Empty, () => Type(string.Empty))));
    }

    /// <summary>Rows bring their own room at the sides.</summary>
    private static Control Wide(Control row)
    {
        row.Margin = new Thickness(-16, 0);
        return row;
    }

    private void Type(string name)
    {
        _isTyping = true;
        _login.BeginTyping(name);
        Fill();
        (name.Length > 0 ? _password : _name)?.Focus();
    }

    /// <summary>The kept password is not right any more: the next thing to do is to type the new one.</summary>
    private void CorrectPassword()
    {
        _isTyping = true;
        // Shown to nobody, and not added to
        _login.Password = string.Empty;
        _login.ShowError("The password kept for this account is not right any more. Type the new one.");
        Fill();
        _password?.Focus();
    }

    private void ShowMore(string name)
    {
        var choices = new List<CardChoice>();
        if (_login.HasPasswordOf(name))
        {
            choices.Add(new CardChoice("Type the password again", () => Type(name)) { Icon = PhoneIcons.Person });
        }

        choices.Add(new CardChoice("Forget this account", () => _cards.Show(new PhoneCard(nameof(ShowMore), $"Forget {name}?",
            "Its password and the places it visited are deleted from this phone. The account itself stays as it is.",
            [
                new CardChoice("Forget it", () => _login.ForgetAccount(name), isMain: true) { IsGrave = true },
                new CardChoice("Cancel", static () => { }),
            ]))) { Icon = PhoneIcons.Close, IsGrave = true });
        _cards.Show(new PhoneCard(nameof(SignInPanel), name, string.Empty, choices) { IsMenu = true });
    }

    /// <summary>
    /// Where to start: seldom changed, so it is one row that opens what there is to choose from. The place stands under
    /// the title: beside it, a long name on a narrow screen left "Star..." of the title.
    /// </summary>
    private static Button StartRow(LoginViewModel login, CardStack cards)
    {
        var row = PhoneStyle.Row(PhoneIcons.Place, "Start at", NameOf(login.StartLocation), Choose);
        var now = row.AboutOf()!;
        row.Padding = new Thickness(0, 6);
        row.AttachedToVisualTree += (_, _) =>
        {
            login.PropertyChanged += OnChanged;
            Tell();
        };
        row.DetachedFromVisualTree += (_, _) => login.PropertyChanged -= OnChanged;
        Tell();
        return row;

        void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(LoginViewModel.StartLocation))
            {
                Tell();
            }
        }

        void Tell()
        {
            now.Text = NameOf(login.StartLocation);
            AutomationProperties.SetName(row, $"Start at, {now.Text}");
        }

        void Choose()
        {
            var (favorites, recent) = login.FindStartPlaces();
            var choices = new List<CardChoice>
            {
                new(NameOf("last"), () => login.StartLocation = "last") { Icon = PhoneIcons.Clock },
                new(NameOf("home"), () => login.StartLocation = "home") { Icon = PhoneIcons.Home },
            };
            choices.AddRange(favorites.Concat(recent).DistinctBy(static place => place.Location).Take(MostPlaces)
                .Select(place => new CardChoice(place.Name, () => login.StartLocation = place.Location) { Icon = PhoneIcons.Place }));
            choices.Add(new CardChoice("Another region…", () => AskRegion(login, cards)) { Icon = PhoneIcons.Map });
            cards.Show(new PhoneCard(nameof(StartRow), "Start at", string.Empty, choices) { IsMenu = true });
        }
    }

    private static void AskRegion(LoginViewModel login, CardStack cards)
    {
        var region = PhoneStyle.Box("Region, or Region/X/Y/Z");
        TextInputOptions.SetShowSuggestions(region, false);
        TextInputOptions.SetReturnKeyType(region, TextInputReturnKeyType.Done);
        cards.Show(new PhoneCard(nameof(AskRegion), "Which region?", string.Empty,
        [
            new CardChoice("Start there", () =>
            {
                if (string.IsNullOrWhiteSpace(region.Text))
                {
                    return false;
                }

                login.StartLocation = region.Text.Trim();
                return true;
            }, IsMain: true),
            new CardChoice("Cancel", static () => { }),
        ], Extra: region) { TypeInto = region });
    }

    private static string NameOf(string start) => start.Trim() switch
    {
        "" or "last" => "My last place",
        "home" => "My home",
        var region => region.Contains('/') && LinkedPlace.Of(region) is { } place ? place.Text : region,
    };

    private static TextBox Box(string label, string property)
    {
        var box = PhoneStyle.Box(label);
        box.UseFloatingPlaceholder = true;
        box.Bind(TextBox.TextProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        return box;
    }

    private static CheckBox Check(string label, string property)
    {
        var check = PhoneStyle.Check(label);
        check.Bind(CheckBox.IsCheckedProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        return check;
    }
}
