using System;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using AXamlIDE.Commands;
using AXamlIDE.Models;
using AXamlIDE.Services.Agents;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Git;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Workspace;
using AXamlIDE.Services.Xaml;
using AXamlIDE.ViewModels;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.SampleData;

/// <summary>Document tabs (editor, preview, diff, image), the Claude panel, the terminal, the dialogs and the main window.</summary>
public static partial class DesignData
{
    private const string SampleXaml = """
        <UserControl xmlns="https://github.com/avaloniaui"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     xmlns:vm="using:Contoso.App.ViewModels"
                     x:Class="Contoso.App.Views.OrdersView"
                     x:DataType="vm:OrdersViewModel">
            <DockPanel>
                <TextBox DockPanel.Dock="Top" Text="{Binding Filter}" Watermark="Filter orders" />
                <ListBox ItemsSource="{Binding Orders}" />
            </DockPanel>
        </UserControl>
        """;

    // ------------------------------------------------------------ document tabs

    /// <summary>An open AXAML file that changed on disk under unsaved edits (the tab's banner shows).</summary>
    private static readonly Lazy<OpenDocument> LazyXamlDocument = new(() =>
    {
        var document = new OpenDocument(SamplePath("Contoso.App/Views/OrdersView.axaml"), SampleXaml, Encoding.UTF8, LanguageIds.Axaml);
        document.Document.Insert(document.Document.TextLength, "\n");   // unsaved
        document.MarkChangedOnDisk();
        return document;
    });

    public static DocumentDockable Document => LazyDocument.Value;

    private static readonly Lazy<DocumentDockable> LazyDocument = new(() => new DocumentDockable(LazyXamlDocument.Value,
        new TabActions(Get<DocumentCommands>(), Get<IClipboardService>(), Get<IDialogService>(), Get<IMessenger>(), Get<DocumentManager>()), PreviewMode.Split, PreviewSplit.SideBySide, previewFirst: false));

    /// <summary>The bar under the sample AXAML tab's editor.</summary>
    public static DocumentStatusViewModel DocumentStatus => Document.Status;

    public static PreviewPaneViewModel PreviewPane => LazyPreviewPane.Value;

    private static readonly Lazy<PreviewPaneViewModel> LazyPreviewPane = new(() =>
        new PreviewPaneViewModel(LazyXamlDocument.Value, Get<XamlLanguageService>(), Get<IMessenger>()));

    public static DiffDockable Diff => LazyDiff.Value;

    private static readonly Lazy<DiffDockable> LazyDiff = new(() =>
    {
        _ = Git;   // the sample repository's status
        var change = new GitChangeItem(new GitChange("Contoso.App/Models/Order.cs", SamplePath("Contoso.App/Models/Order.cs"),
            GitFileState.None, GitFileState.Modified), IsStagedSide: false);
        var diff = new DiffDockable(change, SampleRoot, Get<GitService>(), Get<GitStatusTracker>(), Get<IDocumentHost>());
        diff.ShowSample(
            "public sealed class Order\n{\n    public int Id { get; set; }\n    public Customer Customer { get; set; }\n    public decimal Total { get; set; }\n}\n",
            "public sealed class Order\n{\n    public int Id { get; set; }\n    public Customer? Customer { get; set; }\n    public decimal Total { get; set; }\n    public bool IsOpen { get; set; } = true;\n}\n");
        return diff;
    });

    public static ImageDockable Image => LazyImage.Value;

    private static readonly Lazy<ImageDockable> LazyImage = new(() =>
    {
        // The viewer opens files: a gradient drawn here and saved as one.
        var path = Path.Combine(Path.GetTempPath(), "AXamlIDE-design-sample.png");
        if (!File.Exists(path))
        {
            using var bitmap = new WriteableBitmap(new PixelSize(320, 200), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var pixels = bitmap.Lock())
            {
                var row = new byte[pixels.RowBytes];
                for (var y = 0; y < 200; y++)
                {
                    for (var x = 0; x < 320; x++)
                    {
                        row[x * 4] = (byte)(255 - y);           // blue
                        row[x * 4 + 1] = (byte)(x * 255 / 320); // green
                        row[x * 4 + 2] = 120;                   // red
                        row[x * 4 + 3] = 255;
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, pixels.Address + y * pixels.RowBytes, row.Length);
                }
            }
            bitmap.Save(path, PngBitmapEncoderOptions.Default);
        }
        return new ImageDockable(path);
    });

    // ------------------------------------------------------------ Claude panel and terminal

    public static AgentChatViewModel AgentChat => LazyAgentChat.Value;

    private static readonly Lazy<AgentChatViewModel> LazyAgentChat = new(() =>
    {
        _ = Solution;   // Claude works in the workspace folder
        var chat = Get<AgentChatViewModel>();
        chat.State = AgentChatState.Ready;   // not Idle: nothing is started
        chat.Title = "Orders without a customer";
        chat.UsageText = "34k / 200k tokens";
        chat.UpdateText = "Claude 0.120.1 is available (you have 0.107.2).";
        chat.Items.Add(new UserMessageItem("Why does the orders list crash when an order has no customer?", []));
        chat.Items.Add(new AgentTextItem(isThought: true, null) { Text = "The list binds Customer.Name; a null Customer would throw in the converter." });
        chat.Items.Add(new ToolCallItem(chat, new AcpToolCall("1", true, "Read OrdersViewModel.cs", "read", "completed", null,
            [new AcpLocation(SamplePath("Contoso.App/ViewModels/OrdersViewModel.cs"), 44)])));
        chat.Items.Add(new ToolCallItem(chat, new AcpToolCall("2", true, "Edit Order.cs", "edit", "completed",
            [new AcpDiffContent(SamplePath("Contoso.App/Models/Order.cs"), "    public Customer Customer { get; set; }", "    public Customer? Customer { get; set; }"),
             new AcpDiffContent(SamplePath("Contoso.App/Converters/NoneConverter.cs"), null, "public sealed class NoneConverter : IValueConverter")], null)));
        const string script = "python3 - <<'EOF'\nimport json, sys\nd = json.load(open('orders.json'))\nprint(sum(1 for o in d if o.get('customer') is None))\nEOF";
        chat.Items.Add(new ToolCallItem(chat, new AcpToolCall("3", true, script, "execute", "completed",
            [new AcpTextContent("```console\n12\n```")], null, script, "Count orders with no customer")));
        var plan = new PlanItem();
        plan.Show([new AcpPlanEntry("Find where Customer is read", "completed"), new AcpPlanEntry("Make Customer nullable", "in_progress"),
            new AcpPlanEntry("Show \"(none)\" in the list", "pending")]);
        chat.Items.Add(plan);
        chat.Items.Add(new UserMessageItem("Keep the old converter, don't add a new one", []) { Delivery = "Sent while Claude was working" });
        chat.Items.Add(new AgentTextItem(isThought: false, null)
        {
            Text = "`Order.Customer` can be null for orders imported from the old system, and the list reads `Customer.Name`.\n\n" +
                   "I made `Customer` nullable and the list now shows **(none)** instead:\n\n```csharp\nvar name = order.Customer?.Name ?? \"(none)\";\n```"
        });
        chat.PromptText = "Add a test for it";
        return chat;
    });

    public static TerminalViewModel Terminal => Get<TerminalViewModel>();

    /// <summary>The Run panel before anything has run (a terminal shows nothing in the previewer).</summary>
    public static RunTerminalViewModel RunTerminal => Get<RunTerminalViewModel>();

    // ------------------------------------------------------------ dialogs and windows

    public static NewProjectViewModel NewProject
    {
        get
        {
            var newProject = new NewProjectViewModel(SampleRoot, Get<IDialogService>(), history: new NewProjectHistory(SamplePath("new-project.json")));
            TemplateVariant Variant(string[] frameworks, params TemplateOption[] options) => new(0, frameworks, frameworks[0], "--framework", options);
            var useProgramMain = new TemplateOption("UseProgramMain", "--use-program-main", "Do not use top-level statements",
                "Whether to generate an explicit Program class and Main method instead of top-level statements.", TemplateOptionKind.Bool, "false", []);
            var mvvm = new TemplateOption("MVVMToolkit", "--mvvm", "MVVM toolkit", "MVVM toolkit to use in the template.", TemplateOptionKind.Choice,
                "CommunityToolkit", [new("CommunityToolkit", "CommunityToolkit", ""), new("ReactiveUI", "ReactiveUI", "")]);
            ProjectTemplate[] templates =
            [
                new("Avalonia .NET MVVM App", "avalonia.mvvm", ["C#"], ["Desktop", "Xaml", "Avalonia", "Windows", "Linux", "macOS"])
                {
                    Language = "C#", GroupIdentity = "Avalonia.App.Mvvm",
                    Description = "A cross-platform Avalonia UI Application using the MVVM pattern targeting Desktop",
                    Variants = [Variant(["net11.0", "net10.0"], mvvm)]
                },
                new("Avalonia Cross Platform Application", "avalonia.xplat", ["C#"], ["Desktop", "Xaml", "Avalonia", "Browser", "Mobile", "Android", "iOS"])
                {
                    Language = "C#", GroupIdentity = "Avalonia.App.XPlat",
                    Description = "A cross-platform Avalonia UI Application targeting Desktop, Mobile and Browser with WebAssembly",
                    Variants = [Variant(["net11.0", "net10.0"], mvvm)]
                },
                new("Class Library", "classlib", ["C#"], ["Common", "Library"])
                {
                    Language = "C#", GroupIdentity = "Microsoft.Common.Library",
                    Description = "A project for creating a class library that targets .NET or .NET Standard",
                    Variants = [Variant(["net11.0", "net10.0", "net8.0", "netstandard2.1", "netstandard2.0"])]
                },
                new("Console App", "console", ["C#"], ["Common", "Console"])
                {
                    Language = "C#", GroupIdentity = "Microsoft.Common.Console",
                    Description = "A project for creating a command-line application that can run on .NET on Windows, Linux and macOS",
                    Variants = [Variant(["net11.0", "net10.0", "net8.0"], useProgramMain)]
                },
                new("ASP.NET Core Web API", "webapi", ["C#"], ["Web", "Web API", "API", "Service"])
                {
                    Language = "C#", GroupIdentity = "Microsoft.Web.WebApi",
                    Description = "A project template for creating a RESTful Web API using ASP.NET Core controllers or minimal APIs",
                    Variants = [Variant(["net11.0"])]
                },
                new("Worker Service", "worker", ["C#"], ["Common", "Worker", "Web"])
                {
                    Language = "C#", GroupIdentity = "Microsoft.Worker.Empty",
                    Description = "An empty project template for creating a worker service.",
                    Variants = [Variant(["net11.0"])]
                },
                new("xUnit Test Project", "xunit", ["C#"], ["Test", "xUnit", "Desktop", "Web"])
                {
                    Language = "C#", GroupIdentity = "Microsoft.Test.xUnit",
                    Description = "A project that contains xUnit.net tests that can run on .NET on Windows, Linux and macOS",
                    Variants = [Variant(["net11.0", "net10.0"])]
                }
            ];
            newProject.Show(templates, new NewProjectMemory(["Avalonia.App.Mvvm|C#", "Microsoft.Common.Console|C#"], "net10.0"));
            newProject.SelectedTemplate = newProject.Templates[0];
            return newProject;
        }
    }

    /// <summary>New Project on its last step: the framework and the Console App's options.</summary>
    public static NewProjectViewModel NewProjectOptions
    {
        get
        {
            var newProject = NewProject;
            newProject.SelectedTemplate = newProject.Templates.First(template => template.ShortName == "console");
            newProject.NextCommand.Execute(null);
            newProject.NextCommand.Execute(null);
            return newProject;
        }
    }

    public static AddNewItemViewModel AddNewItem => new(SamplePath("Contoso.App/Views"), SampleRoot);

    public static SaveChangesViewModel SaveChanges => new(
    [
        SamplePath("Contoso.App/Models/Order.cs"),
        SamplePath("Contoso.App/Views/MainWindow.axaml"),
        SamplePath("Contoso.App/ViewModels/MainWindowViewModel.cs"),
    ]);

    public static WarningViewModel Warning => new(
        "Are you sure you want to undo the changes in these 2 files? This can't be undone.",
        [SamplePath("Contoso.App/Models/Order.cs"), SamplePath("Contoso.App/Views/MainWindow.axaml")],
        ["Undo Changes"]);

    /// <summary>Reset's warning: three long choices, so the window has to widen to fit them.</summary>
    public static WarningViewModel WarningManyChoices => new(
        "Move main to 'Show orders without a customer' (4f2a9c1)? The commits after it leave the branch. Mixed keeps " +
        "what they changed as unstaged changes; Soft keeps it staged; Hard deletes it, with every uncommitted change, " +
        "and can't be undone. Don't reset past commits that are already pushed.",
        [], ["Mixed: Keep Changes", "Soft: Keep Changes Staged", "Hard: Delete Changes"]);

    public static CloneRepositoryViewModel CloneRepository => new(SampleRoot, Get<IDialogService>());

    public static AvdSettingsEditor AvdSettings => new(AvdSettingsEditor.NewDefaults("Medium Phone API 36"));

    /// <summary>Phones first, an installed image chosen, downloadable ones below it.</summary>
    public static NewEmulatorViewModel NewEmulator
    {
        get
        {
            var emulator = new NewEmulatorViewModel(null, []);
            emulator.SetChoices(
            [
                new AndroidDeviceProfile("medium_phone", "Medium Phone", "Generic", null),
                new AndroidDeviceProfile("pixel_7", "Pixel 7", "Google", null),
                new AndroidDeviceProfile("tv_1080p", "Television (1080p)", "Google", "android-tv")
            ],
            [
                new AndroidSystemImage("system-images;android-36;google_apis;x86_64", "android-36", "google_apis", "x86_64", "Google APIs Intel x86_64 Atom System Image", true),
                new AndroidSystemImage("system-images;android-36;google_apis_playstore;x86_64", "android-36", "google_apis_playstore", "x86_64", "Google Play Intel x86_64 Atom System Image", false),
                new AndroidSystemImage("system-images;android-35;google_apis;x86_64", "android-35", "google_apis", "x86_64", "Google APIs Intel x86_64 Atom System Image", false),
                new AndroidSystemImage("system-images;android-34;default;x86_64", "android-34", "default", "x86_64", "Intel x86_64 Atom System Image", false)
            ]);
            return emulator;
        }
    }

    /// <summary>A tablet's settings, from a config.ini written to a temporary folder.</summary>
    public static EmulatorSettingsViewModel EmulatorSettings
    {
        get
        {
            var folder = Path.Combine(Path.GetTempPath(), "axamlide-design-avd", "Kiosk_Tablet.avd");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "config.ini"), """
                avd.ini.displayname=Kiosk Tablet
                hw.ramSize=2048M
                disk.dataPartition.size=6G
                hw.cpu.ncore=4
                hw.gpu.enabled=yes
                hw.gpu.mode=auto
                hw.keyboard=yes
                hw.lcd.width=1280
                hw.lcd.height=800
                hw.lcd.density=160
                hw.camera.back=emulated
                showDeviceFrame=yes
                """);
            return new EmulatorSettingsViewModel(new AndroidVirtualDevice("Kiosk_Tablet", "Kiosk Tablet", "36", "Google APIs",
                "x86_64", "10.1in WXGA (Tablet)", "1280 × 800", folder));
        }
    }

    /// <summary>Three emulators: one running, one starting, one stopped.</summary>
    public static AndroidEmulatorsViewModel AndroidEmulators
    {
        get
        {
            var emulators = new AndroidEmulatorsViewModel(Get<IDialogService>(), _ => System.Threading.Tasks.Task.CompletedTask, _ => { });
            var avdFolder = "/home/user/.android/avd/";
            AndroidEmulatorRow Row(string name, string api, string kind, string abi, string profile, string screen, EmulatorState state, string? serial)
                => new(new AndroidVirtualDevice(name.Replace(' ', '_'), name, api, kind, abi, profile, screen, avdFolder + name.Replace(' ', '_') + ".avd"), emulators)
                {
                    State = state,
                    Serial = serial
                };
            emulators.Emulators.Add(Row("Medium Phone API 36", "36", "Google Play", "x86_64", "Medium Phone", "1080 × 2400", EmulatorState.Running, "emulator-5554"));
            emulators.Emulators.Add(Row("Pixel Tablet", "35", "Google APIs", "x86_64", "Pixel Tablet", "2560 × 1600", EmulatorState.Starting, "emulator-5556"));
            emulators.Emulators.Add(Row("Small Phone API 30", "30", "Google APIs", "x86", "Small Phone", "720 × 1280", EmulatorState.Stopped, null));
            emulators.Status = "Starting Pixel Tablet...";
            return emulators;
        }
    }

    public static PublishWizardViewModel PublishWizard => new(SamplePath("Contoso.App/Contoso.App.csproj"), ["net10.0"], new AndroidPasswordMemory());

    public static PublishSettingsViewModel PublishSettings => new(SamplePath("Contoso.App/Contoso.App.csproj"),
        new PublishProfile("FolderProfile", SamplePath("Contoso.App/Properties/PublishProfiles/FolderProfile.pubxml"), "Folder",
            "bin/Release/net10.0/publish/", RuntimeIdentifier: "linux-x64", SelfContained: true, PublishSingleFile: true),
        ["net10.0"], new AndroidPasswordMemory());

    private static PublishProfile AndroidProfile => new("AndroidProfile",
        SamplePath("Contoso.App/Properties/PublishProfiles/AndroidProfile.pubxml"), "Android",
        "bin/Release/net10.0-android/publish/", TargetFramework: "net10.0-android",
        Android: new AndroidPackaging(AndroidPackageKind.Apk, SamplePath("Keys/contoso.keystore"), "contoso"));

    /// <summary>The Publish wizard and Profile settings as an Android app gets them.</summary>
    public static PublishWizardViewModel PublishWizardAndroid => new(SamplePath("Contoso.App/Contoso.App.csproj"), ["net10.0-android"], new AndroidPasswordMemory());

    public static PublishSettingsViewModel PublishSettingsAndroid => new(SamplePath("Contoso.App/Contoso.App.csproj"), AndroidProfile,
        ["net10.0-android"], new AndroidPasswordMemory());

    public static AndroidSigningViewModel AndroidSigning => new(SamplePath("Contoso.App/Contoso.App.csproj"),
        AndroidProfile.Android, new AndroidPasswordMemory());

    public static NewAndroidKeyViewModel NewAndroidKey => new("Contoso.App");

    public static AndroidPublishViewModel AndroidPublish => new(SamplePath("Contoso.App/Contoso.App.csproj"), AndroidProfile,
        new AndroidPasswordMemory()) { VersionName = "1.2", VersionCode = "7", CanEditVersion = true, IsLoading = false };

    public static StartViewModel Start => Get<StartViewModel>();

    /// <summary>The "template update available" notice, open.</summary>
    public static TemplateUpdatesViewModel TemplateUpdates => LazyTemplateUpdates.Value;

    private static readonly Lazy<TemplateUpdatesViewModel> LazyTemplateUpdates = new(() =>
    {
        var updates = Get<TemplateUpdatesViewModel>();
        updates.ShowForDesign([new AXamlIDE.Services.Workspace.TemplateUpdate("Avalonia.Templates", "12.1.4", "12.2.1")]);
        return updates;
    });

    public static SettingsViewModel Settings => Get<SettingsViewModel>();

    public static WelcomeViewModel Welcome => new(Get<WorkspaceViewModel>());

    public static MainWindowViewModel MainWindow => LazyMainWindow.Value;

    private static readonly Lazy<MainWindowViewModel> LazyMainWindow = new(() =>
    {
        _ = Solution;
        _ = Problems;
        _ = Git;   // a repository with changes, so the status bar shows the changes count and the branch
        var main = Get<MainWindowViewModel>();
        // A couple of tabs, so the document strip shows in the preview.
        var documents = Get<DocumentManager>();
        documents.OpenReadOnly(SamplePath("Contoso.App/App.axaml.cs"), "namespace Contoso.App;\n", LanguageIds.CSharp);
        documents.OpenReadOnly(SamplePath("Contoso.App/Views/OrdersView.axaml"), SampleXaml, LanguageIds.Axaml);
        return main;
    });
}
