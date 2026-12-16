using System;
using System.IO;
using System.Reflection;

// Exercise the public Blackjack update using the actual published loader. The
// isolated profile is temporary; the pending module pointer is never committed.
public static class BlackjackUpdateNetworkRunner
{
    private static MethodInfo StaticMethod(Type type, string name)
    {
        MethodInfo method = type.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        if (method == null) throw new InvalidOperationException("Missing method " + name);
        return method;
    }
    public static int Run(string loader, string root)
    {
        object form = null, product = null;
        try
        {
            Directory.CreateDirectory(root);
            Assembly assembly = Assembly.LoadFrom(loader);
            Type updater = assembly.GetType("RMacro.ProductUpdater", true);
            Type window = assembly.GetType("RMacro.ProductWindow", true);
            object selection = StaticMethod(updater, "CheckAndInstallBlackjack").Invoke(null, new object[] { root });
            Type selectionType = selection.GetType();
            Version selected = (Version)selectionType.GetField("Version").GetValue(selection);
            byte[] bytes = (byte[])selectionType.GetField("AssemblyBytes").GetValue(selection);
            Assembly validated = (Assembly)selectionType.GetField("ValidatedAssembly").GetValue(selection);
            bool pending = (bool)selectionType.GetProperty("HasPendingInstallation").GetValue(selection, null);
            if (selected.CompareTo(new Version(0, 3, 0)) < 0 || bytes == null || validated == null || !pending)
                throw new InvalidOperationException("The published loader did not stage a newer verified Blackjack module.");
            Version identity = validated.GetName().Version;
            if (validated.GetName().Name != "BlackjackProduct" || identity.Major != selected.Major ||
                identity.Minor != selected.Minor || identity.Build != selected.Build)
                throw new InvalidOperationException("The staged Blackjack module has the wrong identity or version.");
            string installed = Path.Combine(root, "Products", "blackjack", "installed.txt");
            if (File.Exists(installed) || Directory.Exists(Path.Combine(root, "Products", "rmfish")))
                throw new InvalidOperationException("Staging modified an installed pointer or the RMFish profile.");
            product = StaticMethod(window, "CreateBlackjack").Invoke(null, new object[] {
                selection, Path.Combine(root, "Runtime"), root, (Func<bool>)delegate { return true; } });
            form = product.GetType().GetField("Form").GetValue(product);
            if (form == null || form.GetType().Assembly.GetName().Name != "BlackjackProduct" ||
                (bool)form.GetType().GetProperty("Visible").GetValue(form, null))
                throw new InvalidOperationException("The downloaded module did not create its own unopened window.");
            if (selected.Major == 0 && (selected.Minor == 3 || selected.Minor == 4) && form.GetType().Name != "BlackjackOcrForm")
                throw new InvalidOperationException("The published OCR module did not create its product window.");
            if (selected.Major == 0 && selected.Minor == 4)
            {
                Type windowType = form.GetType();
                if (windowType.GetProperty("FormBorderStyle").GetValue(form, null).ToString() != "None" ||
                    (bool)windowType.GetProperty("ShowInTaskbar").GetValue(form, null) ||
                    !(bool)windowType.GetProperty("TopMost").GetValue(form, null))
                    throw new InvalidOperationException("The staged 0.4.x product is not the compact topmost overlay.");
            }
            ((IDisposable)form).Dispose(); form = null;
            if (!(bool)product.GetType().GetMethod("Finish").Invoke(product, null))
                throw new InvalidOperationException("The test product did not finish cleanly.");
            if (File.Exists(installed)) throw new InvalidOperationException("The test unexpectedly committed the update.");
            Console.WriteLine("::notice title=Live BlackJack product updater::PASS: published Eternal Core 1.5.0 selected, downloaded, verified and created the window of Blackjack " +
                selected.ToString(3) + " in an isolated profile without committing it or modifying RMFish. GTA5 was not tested.");
            return 0;
        }
        catch (Exception ex)
        {
            Exception detail = ex;
            while (detail is TargetInvocationException && detail.InnerException != null) detail = detail.InnerException;
            string text = detail.ToString().Replace("%", "%25").Replace("\r", "%0D").Replace("\n", "%0A");
            if (text.Length > 5000) text = text.Substring(0, 5000);
            Console.WriteLine("::error title=Live BlackJack product updater::" + text);
            return 1;
        }
        finally
        {
            if (form is IDisposable) try { ((IDisposable)form).Dispose(); } catch (Exception) { }
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (Exception) { }
        }
    }
}
