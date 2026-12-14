using System;
using System.Reflection;
using System.Windows.Forms;
using RMacro;

[assembly: AssemblyTitle("BlackJack Helper Product")]
[assembly: AssemblyDescription("BlackJack Helper product module for Eternal Core")]
[assembly: AssemblyProduct("BlackJack Helper")]
[assembly: AssemblyVersion("0.2.1.0")]
[assembly: AssemblyFileVersion("0.2.1.0")]
[assembly: AssemblyInformationalVersion("0.2.1")]

namespace BlackjackHelper
{
    // Same framework-only contract as RMFish. Capture is optional and read-only;
    // revocation stops new observations and closes both advisor windows.
    public static class ProductEntry
    {
        public const int ContractVersion = 1;

        public static Form Create(string directory, string settingsRoot, Func<bool> authorized)
        {
            if (authorized == null) throw new ArgumentNullException("authorized");
            return new BlackjackVisionForm(settingsRoot, authorized);
        }

        public static void Revoke(Form form, string reason)
        {
            BlackjackVisionForm product = form as BlackjackVisionForm;
            if (product == null) throw new ArgumentException("Unexpected BlackJack Helper window.");
            product.RevokeAuthorization(reason);
        }

        public static bool Finish(Form form)
        { BlackjackVisionForm product = form as BlackjackVisionForm; return product != null && product.Finish(); }
    }
}
