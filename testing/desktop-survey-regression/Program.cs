using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InternetCafe.Client;
using InternetCafe.Client.Core;
using InternetCafe.Client.ViewModels;
using Microsoft.Extensions.Configuration;

internal static class Program
{
    private static int checks;
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL: " + name);
        checks++;
    }

    [STAThread]
    private static void Main(string[] args)
    {
        var output = Path.GetFullPath(args.FirstOrDefault() ?? "scratch/survey-check/wpf");
        Directory.CreateDirectory(output);
        var errors = new StringWriter();
        PresentationTraceSources.DataBindingSource.Listeners.Add(new TextWriterTraceListener(errors));
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        var app = new App();
        app.InitializeComponent();
        var notifications = new TestNotifications();
        var operations = new ClientOperations(new StandaloneDemoApi());
        var vm = new MainViewModel(operations, new PollingUpdates(), notifications);
        vm.Username = "gamer"; vm.Password = "Demo@123";
        vm.LoginCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.IsAuthenticated && vm.HasSurveyInvitation, "Eligible published survey is invited after login");
        var invited = vm.InvitedSurvey!;
        vm.OpenInvitedSurveyCommand.Execute(null);
        Check(vm.SelectedTab == 7 && vm.SelectedSurvey?.Id == invited.Id, "Invitation selects the exact survey and tab");
        var window = new MainWindow(vm, new PollingUpdates(), notifications, new ConfigurationBuilder().Build()) { Width = 1280, Height = 850, WindowedMode = true };
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        root.Resources.MergedDictionaries.Add(window.Resources);
        root.DataContext = vm;
        Layout(root);
        var choices = Descendants<ListBox>(root).Where(x => x.DataContext is AnswerViewModel).ToArray();
        Check(choices.Length == vm.Answers.Count && choices.Length > 0, "Every question renders a list of visible answers");
        var list = choices[0]; var answer = (AnswerViewModel)list.DataContext;
        Check(list.Items.Count == answer.Options.Length, "All answer choices are available without opening a dropdown");
        list.SelectedItem = answer.Options[1];
        Layout(root);
        Check(answer.SelectedAnswer == answer.Options[1], "Click selection updates the submitted answer");
        var selected = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
        Check(selected.IsSelected && selected.Background.ToString() == "#FF123B43", "Selected answer has highlighted background");
        Check(Descendants<TextBlock>(selected).Any(x => x.Text == "✓"), "Selected answer has a visible checkmark");
        Capture(root, Path.Combine(output, "survey-selected.png"));
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.Answers[0].SelectedAnswer == answer.Options[1], "Polling preserves a draft answer");
        vm.SelectedTab = 0; Layout(root); Capture(root, Path.Combine(output, "overview-invitation.png"));
        invited = vm.InvitedSurvey!;
        invited.Status = "Closed";
        Check(!vm.HasSurveyInvitation, "Closed survey is not invited");
        invited.Status = "Published"; invited.CustomerIds.Clear();
        Check(!vm.HasSurveyInvitation, "Other recipients are not invited");
        invited.CustomerIds.Add("c-001");
        vm.OpenInvitedSurveyCommand.Execute(null);
        foreach (var item in vm.Answers) item.SelectedAnswer = item.Options[0];
        vm.SubmitSurveyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!vm.HasSurveyInvitation && !vm.CanAnswerSurvey, "Submitting removes the invitation and prevents repeat answers");
        Check(ClientOperations.TryParseTopupAmount("50000", out var amount) && amount == 50000 &&
              !ClientOperations.TryParseTopupAmount("999", out _), "Top-up validation uses the application layer");
        var combo = vm.Combos.First();
        var bonus = ClientOperations.EstimateTopupBonus(combo.Price.ToString("0"), combo, null);
        operations.RequestTopupAsync((int)combo.Price, combo.Id, bonus, "Cash", "").GetAwaiter().GetResult();
        var workspace = operations.GetWorkspaceAsync().GetAwaiter().GetResult();
        Check(workspace.Topups.First().BonusAmount == combo.BonusBalance, "Top-up request preserves the selected combo bonus");
        var product = vm.Products.First(p => p.Stock > 0);
        var computerId = workspace.Sessions.First(session => session.Status == "Active").ComputerId;
        var order = operations.OrderAsync(computerId, [new ClientOrderLine(product.Id, 1, product.Price)], "")
            .GetAwaiter().GetResult();
        Check(order.Total == product.Price, "Order request keeps the product, quantity and expected unit price");
        PresentationTraceSources.DataBindingSource.Flush();
        File.WriteAllText(Path.Combine(output, "binding-errors.log"), errors.ToString());
        Check(string.IsNullOrWhiteSpace(errors.ToString()), "WPF bindings have no runtime errors");
        vm.ShutdownAsync().GetAwaiter().GetResult();
        Console.WriteLine($"PASS: {checks} desktop survey checks (in-memory demo only).");
        app.Shutdown();
    }

    private static void Layout(FrameworkElement root)
    {
        root.Measure(new Size(1280, 850)); root.Arrange(new Rect(0, 0, 1280, 850)); root.UpdateLayout();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        root.UpdateLayout();
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
    private static void Capture(FrameworkElement root, string path)
    {
        var bitmap = new RenderTargetBitmap(1280, 850, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}

internal sealed class TestNotifications : INotificationService
{
    public Task ShowToastAsync(Notification notification) => Task.CompletedTask;
    public Task<ConfirmResult> ShowConfirmAsync(string title, string message, string confirmText = "Xác nhận", string cancelText = "Hủy", NotificationType type = NotificationType.Confirm) => Task.FromResult(new ConfirmResult(false));
    public Task<ConfirmResult> ShowPromptAsync(string title, string message, string placeholder = "", string confirmText = "OK", string cancelText = "Hủy") => Task.FromResult(new ConfirmResult(false));
    public void ClearAll() { }
}
