using System;
using System.Reflection;
using System.Windows.Forms;
using RMacro;

[assembly: AssemblyTitle("BlackJack Helper Product")]
[assembly: AssemblyDescription("BlackJack Helper product module for Eternal Core")]
[assembly: AssemblyProduct("BlackJack Helper")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]
[assembly: AssemblyInformationalVersion("0.1.0")]

namespace BlackjackHelper
{
    // Same framework-only contract as RMFish. This read-only product creates no
    // input worker; revocation still disables calculations immediately.
    public static class ProductEntry
    {
        public const int ContractVersion = 1;

        public static Form Create(string directory, string settingsRoot, Func<bool> authorized)
        {
            if (authorized == null) throw new ArgumentNullException("authorized");
            return new BlackjackForm(authorized);
        }

        public static void Revoke(Form form, string reason)
        {
            BlackjackForm product = form as BlackjackForm;
            if (product == null) throw new ArgumentException("Unexpected BlackJack Helper window.");
            product.RevokeAuthorization(reason);
        }

        public static bool Finish(Form form)
        { return form is BlackjackForm; }
    }
}
