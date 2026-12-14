using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using RMFish;
using RMacro;

internal static class RMacroTestRunner
{
    private static int count, productChecks, blackjackChecks;
    private static Control uiDispatcher;
    private const string User = "fixture_user", UserPassword = "fixture-user-password";
    private const string Admin = "fixture_admin", AdminPassword = "fixture-admin-password";
    private static readonly string Device = new string('a', 64);
    private static readonly string OtherDevice = new string('b', 64);
    private static void Trace(string stage) { Console.WriteLine("STAGE: " + stage); Console.Out.Flush(); }
    private static void Check(bool value, string message)
    { count++; if (!value) throw new Exception("Assertion failed: " + message); }
    private static T Find<T>(Control root, string name) where T : Control
    {
        if (root.Name == name && root is T) return (T)root;
        foreach (Control child in root.Controls) { T found = Find<T>(child, name); if (found != null) return found; }
        return null;
    }
    private static bool VisibleTextContains(Control root, string value)
    {
        if (root.Visible && ((root.Text ?? "").Contains(value) || (root.AccessibleName ?? "").Contains(value))) return true;
        foreach (Control child in root.Controls) if (VisibleTextContains(child, value)) return true;
        return false;
    }
    private static void WaitUntil(Func<bool> test, int milliseconds, string reason)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < milliseconds)
        {
            if (test()) return; Thread.Sleep(20);
        }
        throw new Exception("Timed out: " + reason);
    }
    private static T Field<T>(object target, string name)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field == null) throw new Exception("Missing field " + name);
        return (T)field.GetValue(target);
    }
    private static void Capture(LoaderForm form, bool dashboard, string name)
    {
        string folder = Environment.GetEnvironmentVariable("RMACRO_UI_SCREENSHOTS");
        if (String.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        Control header = Find<Control>(form, "loaderHeader");
        using (Bitmap all = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
        using (Graphics graphics = Graphics.FromImage(all))
        {
            graphics.Clear(Theme.Accent);
            using (Bitmap top = new Bitmap(header.Width, header.Height))
            { header.DrawToBitmap(top, new Rectangle(Point.Empty, top.Size)); graphics.DrawImageUnscaled(top, header.Location); }
            if (!dashboard)
            {
                Control login = Find<Control>(form, "loginPage");
                using (Bitmap page = new Bitmap(login.Width, login.Height))
                { login.DrawToBitmap(page, new Rectangle(Point.Empty, page.Size)); graphics.DrawImageUnscaled(page, login.Location); }
            }
            else
            {
                Control side = Find<Control>(form, "loaderSidebar");
                Control work = Find<Control>(form, Find<Control>(form, "profilePage").Visible ? "profilePage" : "workspacePage");
                using (Bitmap left = new Bitmap(side.Width, side.Height))
                { side.DrawToBitmap(left, new Rectangle(Point.Empty, left.Size)); graphics.DrawImageUnscaled(left, 1, 47); }
                using (Bitmap right = new Bitmap(work.Width, work.Height))
                { work.DrawToBitmap(right, new Rectangle(Point.Empty, right.Size)); graphics.DrawImageUnscaled(right, 191, 47); }
            }
            all.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
        }
    }
    private static string AdminToken(ApiClient api)
    {
        return JsonValues.String(api.Request("/api/admin/login", ApiClient.Body("username", Admin, "password", AdminPassword), null, null), "token");
    }
    private static void Reset(ApiClient api, string admin, long uid)
    { api.Request("/api/admin/users/" + uid + "/reset-hwid", ApiClient.Body(), admin, null); }
    private static void WriteFooter(string path, byte[] payload, uint declaredLength)
    {
        using (BinaryWriter writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write(new byte[] { 0x4d, 0x5a });
            writer.Write(payload); writer.Write(declaredLength);
            writer.Write(Encoding.ASCII.GetBytes("RMACRO_URL_V1"));
        }
    }
    private static void WriteInvalidSession(string directory)
    {
        Directory.CreateDirectory(directory);
        string text = "{\"server\":\"not a url\",\"token\":\"" + new string('x', 43) + "\"}";
        byte[] encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(text),
            Encoding.UTF8.GetBytes("RMacro/session/v1"), DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Path.Combine(directory, "session.dat"), encrypted);
    }
    private static void CheckCore(ApiClient api, string root)
    {
        Check(new ApiClient("http://192.168.0.105:8765").BaseUrl == "http://192.168.0.105:8765", "private LAN HTTP accepted");
        Check(new ApiClient("http://10.1.2.3").BaseUrl == "http://10.1.2.3", "RFC1918 HTTP accepted");
        try { new ApiClient("http://8.8.8.8:8765"); throw new Exception("Public HTTP accepted"); }
        catch (ApiException ex) { Check(ex.Code == "HTTPS_REQUIRED", "public plaintext must be rejected"); }
        try { new ApiClient("https://user:pass@example.com"); throw new Exception("Credentials in URL accepted"); }
        catch (ApiException ex) { Check(ex.Code == "BAD_ADDRESS", "URL credentials must be rejected"); }
        Check(new ApiClient("https://example.com").BaseUrl == "https://example.com", "HTTPS address rejected");
        string lanMessage = ApiClient.NetworkMessage(System.Net.WebExceptionStatus.Timeout, new Uri("http://192.168.0.105:8765"));
        Check(lanMessage.Contains("локальную сеть") && !lanMessage.Contains("192.168"), "LAN failure must explain remote access without showing the address");
        string tlsMessage = ApiClient.NetworkMessage(System.Net.WebExceptionStatus.TrustFailure, new Uri("https://8.8.8.8:8765"));
        Check(tlsMessage.Contains("TLS") && !tlsMessage.Contains("8.8.8.8"), "TLS failure must not expose the configured address");
        Check(ApiClient.NetworkMessage(System.Net.WebExceptionStatus.NameResolutionFailure, new Uri("https://example.com")).Contains("DNS"), "DNS failure classification");
        Trace("API login");
        string token;
        Profile profile = api.Login(User, UserPassword, Device, out token);
        Check(profile.Uid > 0 && profile.Username == User, "login profile/UID");
        Check(profile.Find("rmfish") != null && profile.Remaining(profile.Find("rmfish")) > 0, "subscription in login");
        Check(profile.Games.Count == 2 && profile.Find("test-macro").GameCode == "test-game", "game/product catalog in login");
        Check(profile.Find("unowned-macro").ExpiresAt == null, "unowned product has no entitlement");
        string ownerToken;
        Profile owner = api.Login(Admin, AdminPassword, Device, out ownerToken);
        Check(owner.Username == Admin && owner.Uid > 0 && owner.Uid != profile.Uid, "administrator can log in to loader with site credentials");
        Check(owner.Find("rmfish").ExpiresAt == null && api.GetProfile(ownerToken, Device).Uid == owner.Uid, "administrator has no automatic subscription");
        string configuredPath = Environment.GetEnvironmentVariable("RMACRO_CONFIGURED_EXE");
        if (!String.IsNullOrEmpty(configuredPath))
            Check(ServerSettings.ReadFromExecutable(configuredPath) == api.BaseUrl, "owner-configured EXE endpoint");
        string configProbe = Path.Combine(root, "config-probe.exe");
        File.WriteAllBytes(configProbe, new byte[] { 0x4d, 0x5a });
        Check(ServerSettings.ReadFromExecutable(configProbe) == "http://192.168.0.105:8765", "unconfigured EXE uses owner LAN default");
        ServerSettings.AppendToExecutable(configProbe, api.BaseUrl);
        string stagedProbe = Path.Combine(root, "staged-probe.exe");
        File.WriteAllBytes(stagedProbe, new byte[] { 0x4d, 0x5a });
        ServerSettings.AppendToExecutable(stagedProbe, ServerSettings.ReadFromExecutable(configProbe));
        Check(ServerSettings.ReadFromExecutable(stagedProbe) == api.BaseUrl, "updater preserves owner-configured endpoint");
        ServerSettings.AppendToExecutable(stagedProbe, "http://192.168.0.105:8765");
        Check(ServerSettings.ReadFromExecutable(stagedProbe) == "http://192.168.0.105:8765", "last verified footer wins deterministically");
        byte[] insecure = Encoding.ASCII.GetBytes("http://8.8.8.8");
        WriteFooter(configProbe, insecure, (uint)insecure.Length);
        try { ServerSettings.ReadFromExecutable(configProbe); throw new Exception("Insecure configured endpoint accepted"); }
        catch (InvalidOperationException) { Check(true, "configured public HTTP is rejected"); }
        WriteFooter(configProbe, new byte[] { 0xff }, 1);
        try { ServerSettings.ReadFromExecutable(configProbe); throw new Exception("Malformed configuration accepted"); }
        catch (InvalidOperationException) { Check(true, "configured endpoint must be valid UTF-8"); }
        WriteFooter(configProbe, new byte[] { 0 }, 10000);
        try { ServerSettings.ReadFromExecutable(configProbe); throw new Exception("Oversized configuration accepted"); }
        catch (InvalidOperationException) { Check(true, "oversized configured endpoint is rejected"); }
        Check(api.GetProfile(token, Device).Uid == profile.Uid, "saved token profile");
        try { api.GetProfile(token, OtherDevice); throw new Exception("wrong device accepted"); }
        catch (ApiException ex) { Check(ex.Status == 401, "session must be bound to the device"); }
        Trace("DPAPI persistence");
        string sessionDir = Path.Combine(root, "session-test");
        SessionStore store = new SessionStore(sessionDir); store.Save(api.BaseUrl, token);
        SavedSession saved = store.Load();
        Check(saved != null && saved.Server == api.BaseUrl && saved.Token == token, "DPAPI roundtrip");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(sessionDir, "session.dat"))).Contains(token), "token stored in plaintext");
        store.Save(api.BaseUrl, token); Check(store.Load() != null, "atomic session replacement");
        store.Delete(); Check(store.Load() == null, "logout deletes session");
        WriteInvalidSession(sessionDir);
        Check(store.Load() == null, "malformed saved server URL is ignored without exposing its token");
        Trace("lease and remote reset");
        string admin = AdminToken(api);
        LeaseInfo initial = api.Authorize(token, Device, "rmfish");
        using (ManualResetEvent stopped = new ManualResetEvent(false))
        using (ProductLease monitor = new ProductLease(initial, delegate { return api.Authorize(token, Device, "rmfish"); },
            delegate(string reason) { stopped.Set(); }, 4000, 250))
        {
            Check(monitor.IsValid, "new product lease"); monitor.Start(); Reset(api, admin, profile.Uid);
            Check(stopped.WaitOne(5000), "remote HWID reset must revoke a running lease");
            Check(!monitor.IsValid, "revoked lease remains denied");
        }
        Trace("offline grace");
        using (ManualResetEvent stopped = new ManualResetEvent(false))
        using (ProductLease offline = new ProductLease(new LeaseInfo { ServerTime = 1000, ExpiresAt = 2000 },
            delegate { throw new ApiException(0, "NETWORK", "offline"); }, delegate(string reason) { stopped.Set(); }, 1200, 250))
        {
            Check(offline.IsValid, "offline test lease starts valid"); offline.Start();
            Check(stopped.WaitOne(4000), "offline grace must expire without UI pumping");
            Check(!offline.IsValid, "offline lease remains denied");
        }
    }
    // Load the independently built product DLL into the loader test process.
    // It must accept the same fail-closed authorization gate and direct stop
    // contract as the embedded form; no GTA5 or real mouse input is used.
    private static void CheckSeparateProduct(string root)
    {
        string path = Environment.GetEnvironmentVariable("RMACRO_PRODUCT_DLL");
        if (String.IsNullOrEmpty(path) || !File.Exists(path)) throw new Exception("RMACRO_PRODUCT_DLL is required");
        AssemblyName identity = AssemblyName.GetAssemblyName(path);
        Version version = new Version(identity.Version.Major, identity.Version.Minor, identity.Version.Build);
        Check(identity.Name == "RMFishProduct" && identity.Version.Revision == 0 &&
            version.CompareTo(new Version(ProductUpdateStore.EmbeddedVersion)) >= 0,
            "separate module identity is compatible with the embedded baseline");
        string directory = Path.Combine(root, "separate", "RMacro", "Runtime");
        Directory.CreateDirectory(directory);
        int authorized = 1;
        ProductWindow product = ProductWindow.Create(new ProductSelection { Version = version, AssemblyBytes = File.ReadAllBytes(path) },
            directory, Path.Combine(root, "separate"), delegate { return Interlocked.CompareExchange(ref authorized, 0, 0) == 1; });
        Form form = product.Form;
        try
        {
            form.Show(); Application.DoEvents();
            Type type = form.GetType();
            MethodInfo start = type.GetMethod("StartFishing", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo engineField = type.GetField("engine", BindingFlags.Instance | BindingFlags.NonPublic);
            Check(start != null && engineField != null, "separate product has a functioning fishing worker");
            object engine = engineField.GetValue(form);
            MethodInfo snapshot = engine.GetType().GetMethod("Snapshot"), wait = engine.GetType().GetMethod("WaitForStop");
            Func<bool> running = delegate
            {
                object value = snapshot.Invoke(engine, null);
                return (bool)value.GetType().GetField("Running").GetValue(value);
            };
            start.Invoke(form, null);
            WaitUntil(running, 5000, "separate product worker starts while authorized");
            Exception failure = null;
            Thread revoke = new Thread(delegate()
            {
                try { Interlocked.Exchange(ref authorized, 0); product.Revoke("Тест отзыва доступа."); }
                catch (Exception ex) { failure = ex; }
            });
            revoke.IsBackground = true; revoke.Start();
            Check(revoke.Join(5000) && failure == null, "separate product receives stop from the independent lease thread");
            Check((bool)wait.Invoke(engine, new object[] { 5000 }) && !running(), "revocation stops the separate product worker");
            start.Invoke(form, null);
            Check(!running(), "a revoked product cannot restart its worker");
        }
        finally { form.Close(); Application.DoEvents(); }
        Check(product.Finish(), "separate product reports worker shutdown before releasing the mutex");
    }

    // Use a real WinForms message loop, just like production. The test thread
    // can deliberately block it to prove the lease stop remains independent.
    private sealed class UiHost : IDisposable
    {
        public LoaderForm Form;
        private readonly ApplicationContext context;

        public UiHost(ApplicationContext context, string directory, string address)
        {
            this.context = context;
            // Creation must be dispatched to the UI thread; supplied context is
            // serviced by the single Application.Run on Main's STA thread.
            if (uiDispatcher == null) throw new Exception("UI dispatcher unavailable");
            uiDispatcher.Invoke((MethodInvoker)delegate
            {
                Form = new LoaderForm(directory, Device, address);
                context.MainForm = Form;
                Form.Show();
            });
        }
        public void Run(Action<LoaderForm> action)
        {
            Form.Invoke((MethodInvoker)delegate { action(Form); });
        }
        public T Value<T>(Func<LoaderForm, T> action)
        {
            T value = default(T);
            Run(delegate(LoaderForm form) { value = action(form); });
            return value;
        }
        public void Dispose()
        {
            Run(delegate(LoaderForm f) { context.MainForm = null; f.Close(); });
        }
    }

    // Exercise the independently built DLL through the real loader and lease,
    // using deterministic metadata rather than an unpublished GitHub release.
    private static void CheckLoaderModule(UiHost host)
    {
        string path = Environment.GetEnvironmentVariable("RMACRO_PRODUCT_DLL");
        AssemblyName identity = AssemblyName.GetAssemblyName(path);
        Version version = new Version(identity.Version.Major, identity.Version.Minor, identity.Version.Build);
        LoaderForm.ResolveProduct = delegate(string local)
        {
            Interlocked.Increment(ref productChecks);
            byte[] bytes = File.ReadAllBytes(path);
            UpdateRelease release = new UpdateRelease { Version = version, Tag = "rmfish-product-v" + version.ToString(3),
                AssetName = "RMFishProduct.dll", Size = bytes.Length, Sha256 = LoaderUpdater.Hash(bytes) };
            ProductSelection prepared = ProductUpdateStore.CheckAndInstall(local, new Version(0, 0, 0),
                delegate(Version current) { return release; }, delegate(UpdateRelease r) { return bytes; }, ProductWindow.ValidateModule);
            if (!prepared.HasPendingInstallation || File.Exists(Path.Combine(local, "Products", "rmfish", "installed.txt")))
                throw new Exception("The module was committed before its window opened.");
            return prepared;
        };
        host.Run(delegate(LoaderForm form) { Find<SoftButton>(form, "launchButton").PerformClick(); });
        WaitUntil(delegate { return host.Value(delegate(LoaderForm f) { Form p = Field<Form>(f, "fishForm");
            return p != null && p.Visible && !Field<bool>(f, "busy"); }); }, 12000, "separate RMFish module opens through loader");
        string localDirectory = host.Value(delegate(LoaderForm f) { return Field<string>(f, "localDirectory"); });
        Check(File.Exists(Path.Combine(localDirectory, "Products", "rmfish", "installed.txt")),
            "a verified module is committed after its real loader window opens");
        Form product = host.Value(delegate(LoaderForm f) { return Field<Form>(f, "fishForm"); });
        ProductLease lease = host.Value(delegate(LoaderForm f) { return Field<ProductLease>(f, "lease"); });
        Check(product.GetType().Assembly.GetName().Name == "RMFishProduct" && lease.IsValid,
            "loader selected the separate module under an active lease");
        Type type = product.GetType();
        MethodInfo start = type.GetMethod("StartFishing", BindingFlags.Instance | BindingFlags.NonPublic);
        object engine = type.GetField("engine", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(product);
        MethodInfo snapshot = engine.GetType().GetMethod("Snapshot"), wait = engine.GetType().GetMethod("WaitForStop");
        Func<bool> running = delegate
        {
            object state = snapshot.Invoke(engine, null);
            return (bool)state.GetType().GetField("Running").GetValue(state);
        };
        host.Run(delegate(LoaderForm form) { start.Invoke(product, null); });
        WaitUntil(running, 5000, "separate module worker starts under loader lease");
        Exception failure = null;
        Thread revoke = new Thread(delegate()
        {
            try { typeof(ProductLease).GetMethod("Invalidate", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(lease, new object[] { "Test lease revocation." }); }
            catch (Exception ex) { failure = ex; }
        });
        revoke.IsBackground = true; revoke.Start();
        Check(revoke.Join(5000) && failure == null && !lease.IsValid, "separate module lease invalidates independently of UI");
        Check((bool)wait.Invoke(engine, new object[] { 5000 }) && !running(), "lease revocation stops the separate module worker");
        host.Run(delegate(LoaderForm form) { if (!product.IsDisposed) product.Close(); });
        WaitUntil(delegate { return host.Value(delegate(LoaderForm f) { return Field<Form>(f, "fishForm") == null &&
            Field<ProductWindow>(f, "drainingFish") == null && !Field<bool>(f, "busy"); }); }, 7000, "module window and worker drain");
        using (Mutex probe = new Mutex(false, @"Local\RMFish"))
        {
            bool acquired = false;
            try { acquired = probe.WaitOne(0, false); } catch (AbandonedMutexException) { acquired = true; }
            Check(acquired, "loader releases the product mutex only after the module is drained");
            if (acquired) probe.ReleaseMutex();
        }
        LoaderForm.ResolveProduct = delegate(string ignored)
        { Interlocked.Increment(ref productChecks); return new ProductSelection { Version = new Version(ProductUpdateStore.EmbeddedVersion) }; };
    }

    private static void TraceUi(LoaderForm form)
    {
        Profile data = Field<Profile>(form, "profile");
        Label warning = Find<Label>(form, "warningText"), login = Find<Label>(form, "loginMessage");
        Trace("UI state: busy=" + Field<bool>(form, "busy") + " dashboard=" + Find<Control>(form, "dashboardPage").Visible +
            " login=" + Find<Control>(form, "loginPage").Visible + " profile=" + (data != null) +
            " bannerBytes=" + Convert.ToBase64String(Encoding.UTF8.GetBytes(warning.Text)) +
            " loginBytes=" + Convert.ToBase64String(Encoding.UTF8.GetBytes(login.Text)));
    }

    private static void CheckGui(ApiClient api, string root, ApplicationContext context)
    {
        Trace("open login window");
        List<string> openedSupport = new List<string>();
        SupportLink.Launcher = delegate(string url) { openedSupport.Add(url); };
        string adminToken = AdminToken(api);
        long deadline = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds + 86400;
        Dictionary<string, object> keyResult = api.Request("/api/admin/keys", ApiClient.Body("product", "test-macro", "seconds", 3600,
            "activate_before", deadline, "max_users", 1, "max_activations", 1, "max_per_user", 1), adminToken, null);
        string issuedKey = JsonValues.String(keyResult, "key");
        string local = Path.Combine(root, "profile", "RMacro");
        Directory.CreateDirectory(local);
        using (UiHost first = new UiHost(context, local, api.BaseUrl))
        {
            first.Run(delegate(LoaderForm form)
            {
                Check(form.FormBorderStyle == FormBorderStyle.None && form.Text.StartsWith("Eternal Core", StringComparison.Ordinal), "branded title bar");
                Find<SoftButton>(form, "loginSupport").PerformClick();
                Check(openedSupport.Count == 1 && openedSupport[0] == "https://discord.gg/jVKudmmBbA", "login support opens the requested Discord URL");
                Check(Find<Control>(form, "loginPage").Visible, "login page opens first");
                Check(!Find<Control>(form, "dashboardPage").Visible, "dashboard must be hidden before login");
                Check(Find<Control>(form, "serverEditor") == null, "server address is not a login field");
                Check(!VisibleTextContains(form, api.BaseUrl), "server address is not displayed on login");
                Capture(form, false, "01-login");
                Find<TextBox>(form, "usernameEditor").Text = User;
                Find<TextBox>(form, "passwordEditor").Text = UserPassword;
                Trace("submit GUI login");
                Find<SoftButton>(form, "loginButton").PerformClick();
            });
            WaitUntil(delegate { return first.Value(delegate(LoaderForm f) { return Find<Control>(f, "dashboardPage").Visible && !Field<bool>(f, "busy"); }); }, 12000, "login did not complete");
            first.Run(delegate(LoaderForm form)
            {
                Check(Find<TextBox>(form, "passwordEditor").Text.Length == 0, "password remains in input");
                string banner = Find<Label>(form, "warningText").Text;
                Check(banner.Contains("RMFish"), "soon-expiring subscription warning; banner length=" + banner.Length);
                Check(Find<Label>(form, "uidValue").Text.Length >= 8, "UID shown");
                Check(new SessionStore(local).Load() != null, "remembered login saved");
                CatalogList games = Find<CatalogList>(form, "gameList"), macros = Find<CatalogList>(form, "macroList");
                Check(games.Count == 2 && games.SelectedCode == "gta5", "game chooser includes GTA5 and the second game");
                Check(macros.Count == 1 && macros.SelectedCode == "rmfish", "only owned GTA5 macros are listed");
                games.SelectCode("test-game");
                Check(macros.Count == 1 && macros.SelectedCode == "test-macro", "game selection filters owned macros");
                Check(!Find<SoftButton>(form, "launchButton").Enabled, "unimplemented macro cannot launch RMFish");
                games.SelectCode("gta5");
                Check(macros.SelectedCode == "rmfish" && Find<SoftButton>(form, "launchButton").Enabled, "RMFish selected and launch enabled");
                Check(!VisibleTextContains(form, api.BaseUrl), "server address is not displayed in library");
                Trace("GUI login complete"); Capture(form, true, "02-products");
            });
        }
        Trace("restore saved session");
        using (UiHost restored = new UiHost(context, local, api.BaseUrl))
        {
            try { WaitUntil(delegate { return restored.Value(delegate(LoaderForm f) { return Find<Control>(f, "dashboardPage").Visible && !Field<bool>(f, "busy"); }); }, 12000, "automatic login"); }
            catch { restored.Run(TraceUi); throw; }
            restored.Run(delegate(LoaderForm form)
            {
                Check(Find<Label>(form, "warningText").Text.Contains("Скоро"), "warning shown on saved login");
                Find<SoftButton>(form, "navProfile").PerformClick();
                Check(Find<Control>(form, "profilePage").Visible, "profile navigation");
                Check(Find<DarkLogBox>(form, "subscriptionList").Editor.Text.Contains("RMFish"), "profile lists product");
                Check(!Find<DarkLogBox>(form, "subscriptionList").Editor.Text.Contains("Невыданный"), "profile does not list unowned macros");
                Check(!VisibleTextContains(form, api.BaseUrl), "server address is not displayed in profile");
                Find<SoftButton>(form, "profileSupport").PerformClick();
                Check(openedSupport.Count == 2 && openedSupport[1] == SupportLink.Url, "profile support opens the requested Discord URL");
                Check(Find<TextBox>(form, "oldPasswordEditor").UseSystemPasswordChar && Find<TextBox>(form, "newPasswordEditor").UseSystemPasswordChar &&
                    Find<TextBox>(form, "confirmPasswordEditor").UseSystemPasswordChar, "password fields are masked");
                Capture(form, true, "03-profile");
                Find<TextBox>(form, "activationKeyEditor").Text = issuedKey;
                Find<SoftButton>(form, "activateKeyButton").PerformClick();
            });
            WaitUntil(delegate { return restored.Value(delegate(LoaderForm f) { return !Field<bool>(f, "busy") && Find<Label>(f, "keyMessage").Text.Contains("Ключ активирован"); }); }, 12000, "key activation");
            restored.Run(delegate(LoaderForm form)
            {
                Check(Find<TextBox>(form, "activationKeyEditor").Text.Length == 0, "activated key removed from field");
                Check(Field<Profile>(form, "profile").Remaining(Field<Profile>(form, "profile").Find("test-macro")) > 4 * 86400, "key activation updates profile entitlement");
                Find<TextBox>(form, "oldPasswordEditor").Text = UserPassword;
                Find<TextBox>(form, "newPasswordEditor").Text = "changed-fixture-user-password";
                Find<TextBox>(form, "confirmPasswordEditor").Text = "mismatch";
                Find<SoftButton>(form, "changePasswordButton").PerformClick();
                Check(Find<Label>(form, "passwordMessage").Text.Contains("не совпадают"), "password confirmation checked before sending");
                Find<TextBox>(form, "confirmPasswordEditor").Text = "changed-fixture-user-password";
                Find<SoftButton>(form, "changePasswordButton").PerformClick();
            });
            WaitUntil(delegate { return restored.Value(delegate(LoaderForm f) { return !Field<bool>(f, "busy") && Find<Label>(f, "passwordMessage").Text.Contains("Пароль изменён"); }); }, 12000, "profile password change");
            restored.Run(delegate(LoaderForm form)
            {
                Check(Find<TextBox>(form, "oldPasswordEditor").Text.Length == 0 && Find<TextBox>(form, "newPasswordEditor").Text.Length == 0 &&
                    Find<TextBox>(form, "confirmPasswordEditor").Text.Length == 0, "password fields cleared");
                Find<SoftButton>(form, "navProducts").PerformClick();
            });
            string changedToken;
            Check(api.Login(User, "changed-fixture-user-password", Device, out changedToken).Uid > 0 && changedToken.Length > 0, "new profile password works at next login");
            Trace("open separate module through loader"); CheckLoaderModule(restored);
            restored.Run(delegate(LoaderForm form)
            { Trace("open embedded product"); Find<SoftButton>(form, "launchButton").PerformClick(); });
            WaitUntil(delegate { return restored.Value(delegate(LoaderForm f) { MainForm fish = Field<MainForm>(f, "fishForm"); return fish != null && fish.Visible; }); }, 12000, "embedded RMFish opens");
            Trace("product window opened");
            Check(productChecks == 2, "a product update check runs before each RMFish window opens");
            MainForm product = restored.Value(delegate(LoaderForm f) { return Field<MainForm>(f, "fishForm"); });
            ProductLease lease = restored.Value(delegate(LoaderForm f) { return Field<ProductLease>(f, "lease"); });
            Check(lease.IsValid, "active GUI lease");
            Check(!File.Exists(Path.Combine(local, "Runtime", "RMFish.exe")) && !File.Exists(Path.Combine(local, "Runtime", "RMFish.ps1")), "no separate executable or source script installed");
            FishingEngine engine = Field<FishingEngine>(product, "engine");
            restored.Run(delegate(LoaderForm form)
            {
                PowerButton start = Find<PowerButton>(product, "powerButton");
                Check(start != null && start.Enabled, "RMFish power control is available");
                Trace("start worker"); start.PerformClick();
            });
            WaitUntil(delegate { return engine.Snapshot().Running; }, 5000, "RMFish worker starts without GTA5");
            long uid = restored.Value(delegate(LoaderForm f) { return Field<Profile>(f, "profile").Uid; });
            MethodInfo startFishing = typeof(MainForm).GetMethod("StartFishing", BindingFlags.Instance | BindingFlags.NonPublic);
            using (ManualResetEvent blocked = new ManualResetEvent(false))
            using (ManualResetEvent release = new ManualResetEvent(false))
            using (ManualResetEvent f8Complete = new ManualResetEvent(false))
            {
                Exception f8Error = null;
                restored.Form.BeginInvoke((MethodInvoker)delegate
                {
                    blocked.Set();
                    try { release.WaitOne(); startFishing.Invoke(product, null); }
                    catch (Exception ex) { f8Error = ex; }
                    finally { f8Complete.Set(); }
                });
                Check(blocked.WaitOne(5000), "UI could not be blocked");
                try
                {
                    Trace("revoke worker from server while UI blocked");
                    string admin = AdminToken(api); Reset(api, admin, uid);
                    MethodInfo renew = typeof(ProductLease).GetMethod("Renew", BindingFlags.Instance | BindingFlags.NonPublic);
                    Check(renew != null, "lease renew method");
                    Thread renewal = new Thread(delegate() { renew.Invoke(lease, null); }); renewal.IsBackground = true; renewal.Start();
                    Check(renewal.Join(7000), "lease renewal while UI blocked");
                    Check(!lease.IsValid, "reset revokes lease while UI is blocked");
                    Check(engine.WaitForStop(5000), "revocation requested an independent worker stop");
                    Trace("worker stopped while UI blocked");
                }
                finally { release.Set(); }
                Check(f8Complete.WaitOne(7000), "F8 gate check did not return");
                if (f8Error != null) throw new Exception("F8 gate test failed", f8Error);
                Check(!engine.Snapshot().Running, "revoked F8/start path cannot restart");
            }
            Trace("logout and close");
            restored.Run(delegate(LoaderForm form)
            {
                if (!product.IsDisposed) product.Close();
                if (Find<Control>(form, "dashboardPage").Visible) Find<SoftButton>(form, "logoutButton").PerformClick();
            });
            WaitUntil(delegate { return new SessionStore(local).Load() == null; }, 7000, "logout clears remembered session");
            Check(new SessionStore(local).Load() == null, "logout clears remembered session");
        }
        Trace("reject saved token from a different server");
        new SessionStore(local).Save("https://example.com", new string('x', 43));
        using (UiHost changed = new UiHost(context, local, api.BaseUrl))
        {
            WaitUntil(delegate { return new SessionStore(local).Load() == null; }, 5000, "different-server token must be removed");
            changed.Run(delegate(LoaderForm form)
            {
                Check(Find<Control>(form, "loginPage").Visible, "server change requires new login");
                Check(Field<Profile>(form, "profile") == null, "old server token was not reused");
            });
        }
        Trace("LAN warning and hidden address");
        using (UiHost lan = new UiHost(context, Path.Combine(root, "lan-profile"), "http://192.168.0.105:8765"))
        {
            lan.Run(delegate(LoaderForm form)
            {
                Check(Find<Label>(form, "sessionNote").Text.Contains("не шифрует"), "LAN HTTP warning shown");
                Check(!VisibleTextContains(form, "192.168.0.105"), "LAN address hidden from user");
            });
        }
        Trace("ignore a malformed saved server address");
        WriteInvalidSession(local);
        using (UiHost malformed = new UiHost(context, local, api.BaseUrl))
        {
            Thread.Sleep(250); // allow Shown/RestoreAsync to run
            malformed.Run(delegate(LoaderForm form)
            {
                Check(Find<Control>(form, "loginPage").Visible && Field<Profile>(form, "profile") == null,
                    "a malformed saved endpoint leaves a usable login rather than crashing or sending a token");
            });
        }
    }
    private static void CheckBlackjackGui(ApiClient api, string root, ApplicationContext context)
    {
        Trace("BlackJack Helper through loader with separate subscription and updates");
        string admin = AdminToken(api);
        api.Request("/api/admin/products", ApiClient.Body("code", "blackjack", "name", "BlackJack Helper", "game_code", "gta5"), admin, null);
        Dictionary<string, object> user = api.Request("/api/admin/users", ApiClient.Body("username", "blackjack_fixture", "password", "blackjack-fixture-password"), admin, null);
        long uid = JsonValues.Integer(user, "uid");
        api.Request("/api/admin/users/" + uid + "/grant", ApiClient.Body("product", "blackjack", "seconds", 3600), admin, null);
        string modulePath = Environment.GetEnvironmentVariable("RMACRO_BLACKJACK_DLL");
        if (String.IsNullOrEmpty(modulePath) || !File.Exists(modulePath)) throw new Exception("RMACRO_BLACKJACK_DLL is required");
        byte[] module = File.ReadAllBytes(modulePath);
        AssemblyName identity = AssemblyName.GetAssemblyName(modulePath);
        Version moduleVersion = new Version(identity.Version.Major, identity.Version.Minor, identity.Version.Build);
        Check(identity.Name == "BlackjackProduct" && moduleVersion > new Version(ProductUpdateStore.BlackjackEmbeddedVersion),
            "BlackJack module is newer than the unchanged embedded baseline");
        bool rejected = false;
        try { ProductWindow.ValidateModule(module, moduleVersion); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "BlackJack module cannot satisfy the RMFish contract");
        int checksBefore = productChecks, blackjackBefore = blackjackChecks;
        using (UiHost host = new UiHost(context, Path.Combine(root, "blackjack-profile"), api.BaseUrl))
        {
            host.Run(delegate(LoaderForm form)
            {
                Find<TextBox>(form, "usernameEditor").Text = "blackjack_fixture";
                Find<TextBox>(form, "passwordEditor").Text = "blackjack-fixture-password";
                Find<SoftButton>(form, "loginButton").PerformClick();
            });
            WaitUntil(delegate { return host.Value(delegate(LoaderForm f) { return Find<Control>(f, "dashboardPage").Visible && !Field<bool>(f, "busy"); }); }, 12000, "Blackjack login");
            host.Run(delegate(LoaderForm form)
            {
                CatalogList macros = Find<CatalogList>(form, "macroList");
                Check(macros.Count == 1 && macros.SelectedCode == "blackjack", "Blackjack appears without RMFish access");
                Check(Find<SoftButton>(form, "launchButton").Enabled, "Blackjack launch enabled");
                Find<SoftButton>(form, "launchButton").PerformClick();
            });
            WaitUntil(delegate { return host.Value(delegate(LoaderForm f) { Form window = Field<Form>(f, "fishForm"); return window is BlackjackForm && window.Visible; }); }, 12000, "embedded Blackjack opens");
            Check(productChecks == checksBefore && blackjackChecks == blackjackBefore + 1, "Blackjack checks only its own updates");
            ProductLease lease = host.Value(delegate(LoaderForm f) { return Field<ProductLease>(f, "lease"); });
            Check(lease.IsValid, "Blackjack server lease valid");
            host.Run(delegate(LoaderForm form)
            {
                Form window = Field<Form>(form, "fishForm");
                ((ComboBox)window.Controls.Find("blackjackDealer", false)[0]).SelectedItem = "Q";
                ((TextBox)window.Controls.Find("blackjackCards", false)[0]).Text = "8 10";
                Check(((Label)window.Controls.Find("blackjackAdvice", false)[0]).Text == "ХВАТИТ", "integrated Blackjack advice");
                window.Close();
            });
            WaitUntil(delegate { return host.Value(delegate(LoaderForm f) { return Field<Form>(f, "fishForm") == null; }); }, 12000, "embedded Blackjack closes");

            LoaderForm.ResolveBlackjack = delegate(string local)
            {
                Interlocked.Increment(ref blackjackChecks);
                UpdateRelease release = new UpdateRelease { Version = moduleVersion, Tag = "blackjack-product-v" + moduleVersion.ToString(3),
                    AssetName = "BlackjackProduct.dll", Size = module.Length, Sha256 = LoaderUpdater.Hash(module) };
                ProductSelection prepared = ProductUpdateStore.CheckAndInstall(ProductDefinition.Blackjack, local, new Version(ProductUpdateStore.BlackjackEmbeddedVersion),
                    delegate(Version current) { return release; }, delegate(UpdateRelease r) { return module; }, ProductWindow.ValidateBlackjackModule);
                if (!prepared.HasPendingInstallation || File.Exists(Path.Combine(local, "Products", "blackjack", "installed.txt")))
                    throw new Exception("Blackjack module was committed before its window opened.");
                return prepared;
            };
            host.Run(delegate(LoaderForm form) { Find<SoftButton>(form, "launchButton").PerformClick(); });
            WaitUntil(delegate { return host.Value(delegate(LoaderForm f) { Form window = Field<Form>(f, "fishForm");
                return window != null && window.Visible && window.GetType().Assembly.GetName().Name == "BlackjackProduct" && !Field<bool>(f, "busy"); }); }, 12000, "separate Blackjack module opens");
            host.Run(delegate(LoaderForm form)
            {
                Form window = Field<Form>(form, "fishForm");
                Check(!((CheckBox)window.Controls.Find("visionWatching", false)[0]).Checked,
                    "BlackJack screen observation is opt-in");
                Check(window.Controls.Find("visionManual", false).Length == 1,
                    "separate BlackJack module retains the manual fallback");
            });
            Check(File.Exists(Path.Combine(root, "blackjack-profile", "Products", "blackjack", "installed.txt")),
                "Blackjack module commits only after its real window opens");
            Check(!File.Exists(Path.Combine(root, "blackjack-profile", "Products", "rmfish", "installed.txt")),
                "Blackjack update does not modify the RMFish installation");
            lease = host.Value(delegate(LoaderForm f) { return Field<ProductLease>(f, "lease"); });
            api.Request("/api/admin/users/" + uid + "/revoke", ApiClient.Body("product", "blackjack"), admin, null);
            typeof(ProductLease).GetMethod("Renew", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(lease, null);
            WaitUntil(delegate { return host.Value(delegate(LoaderForm f) { return Field<Form>(f, "fishForm") == null; }); }, 12000, "revoked separate Blackjack closes");
            Check(!lease.IsValid, "revoked Blackjack lease invalid");

            // With both entitlements, switching products closes the previous
            // window and cannot accidentally show or reuse the wrong lease.
            api.Request("/api/admin/users/" + uid + "/grant", ApiClient.Body("product", "blackjack", "seconds", 3600), admin, null);
            api.Request("/api/admin/users/" + uid + "/grant", ApiClient.Body("product", "rmfish", "seconds", 3600), admin, null);
            LoaderForm.ResolveBlackjack = delegate(string ignored)
            { Interlocked.Increment(ref blackjackChecks); return new ProductSelection { Version = new Version(ProductUpdateStore.BlackjackEmbeddedVersion) }; };
            WaitUntil(delegate { return host.Value(delegate(LoaderForm f) { Profile p = Field<Profile>(f, "profile");
                bool refreshing = Field<bool>(f, "refreshing");
                bool both = p != null && p.Find("blackjack") != null && p.Find("rmfish") != null &&
                    p.Find("blackjack").Active && p.Find("rmfish").Active;
                if (!refreshing && !both) Find<SoftButton>(f, "refreshProfile").PerformClick();
                return !refreshing && both; }); }, 12000, "both product grants refreshed");
            host.Run(delegate(LoaderForm form)
            {
                Find<CatalogList>(form, "macroList").SelectCode("rmfish");
                Find<SoftButton>(form, "launchButton").PerformClick();
            });
            WaitUntil(delegate { return host.Value(delegate(LoaderForm f) { return Field<Form>(f, "fishForm") is MainForm && !Field<bool>(f, "busy"); }); }, 12000, "RMFish opens for switching");
            Form previous = host.Value(delegate(LoaderForm f) { return Field<Form>(f, "fishForm"); });
            host.Run(delegate(LoaderForm form)
            {
                Find<CatalogList>(form, "macroList").SelectCode("blackjack");
                Check(Find<SoftButton>(form, "launchButton").Text.Contains("Открыть"), "selecting another product does not show the wrong window");
                Find<SoftButton>(form, "launchButton").PerformClick();
            });
            WaitUntil(delegate { return host.Value(delegate(LoaderForm f) { return Field<Form>(f, "fishForm") is BlackjackForm && !Field<bool>(f, "busy"); }); }, 12000, "switch to Blackjack");
            Check(host.Value(delegate(LoaderForm f) { return previous.IsDisposed && Field<string>(f, "activeProductCode") == "blackjack"; }),
                "switch closes RMFish and binds the Blackjack lease");
            Check(productChecks == checksBefore + 1, "Blackjack launches did not trigger RMFish update checks");
        }
    }
    [STAThread]
    public static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "rmacro-gui-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            string port = Environment.GetEnvironmentVariable("RMACRO_TEST_PORT");
            if (String.IsNullOrEmpty(port)) throw new Exception("RMACRO_TEST_PORT is required");
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            // The updater is independently tested; the GUI test must not
            // depend on GitHub availability or a real public product release.
            LoaderForm.ResolveProduct = delegate(string ignored)
            { Interlocked.Increment(ref productChecks); return new ProductSelection { Version = new Version(ProductUpdateStore.EmbeddedVersion) }; };
            LoaderForm.ResolveBlackjack = delegate(string ignored)
            { Interlocked.Increment(ref blackjackChecks); return new ProductSelection { Version = new Version(ProductUpdateStore.BlackjackEmbeddedVersion) }; };
            ApiClient api = new ApiClient("http://127.0.0.1:" + port);
            CheckCore(api, root);
            CheckSeparateProduct(root);
            using (ApplicationContext context = new ApplicationContext())
            {
                Exception uiError = null;
                using (ManualResetEvent finished = new ManualResetEvent(false))
                using (Control dispatcher = new Control())
                {
                    dispatcher.CreateControl(); uiDispatcher = dispatcher;
                    dispatcher.BeginInvoke((MethodInvoker)delegate
                    {
                        Thread tester = new Thread(delegate()
                        {
                            try { CheckGui(api, root, context); CheckBlackjackGui(api, root, context); }
                            catch (Exception ex) { uiError = ex; }
                            finally { finished.Set(); dispatcher.BeginInvoke((MethodInvoker)delegate { context.ExitThread(); }); }
                        });
                        tester.IsBackground = true; tester.Start();
                    });
                    Application.Run(context);
                    if (!finished.WaitOne(10000)) throw new Exception("GUI test did not finish");
                    if (uiError != null) throw new Exception("GUI integration failed", uiError);
                }
            }
            Console.WriteLine("PASS: " + count + " RMacro API, DPAPI, UI, authorization and independent stop assertions.");
            Console.WriteLine("No real GTA5 or physical keyboard was tested.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { try { Directory.Delete(root, true); } catch (Exception) { } }
    }
}
