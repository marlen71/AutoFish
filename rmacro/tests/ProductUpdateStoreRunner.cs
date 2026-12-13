using System;
using System.IO;
using System.Security.Cryptography;
using RMacro;

public static class ProductUpdateStoreRunner
{
    private static int assertions;
    private static void Check(bool value, string message)
    { assertions++; if (!value) throw new Exception("FAIL: " + message); }
    private static string Hash(byte[] bytes)
    {
        using (SHA256 sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }
    private static UpdateRelease Release(Version version, byte[] bytes)
    {
        return new UpdateRelease { Version = version, Tag = "rmfish-product-v" + version.ToString(3),
            AssetName = "RMFishProduct.dll", Sha256 = Hash(bytes), Size = bytes.Length };
    }
    private static UpdateRelease BlackjackRelease(Version version, byte[] bytes)
    {
        return new UpdateRelease { Version = version, Tag = "blackjack-product-v" + version.ToString(3),
            AssetName = "BlackjackProduct.dll", Sha256 = Hash(bytes), Size = bytes.Length };
    }
    public static int Main(string[] args)
    {
        string root = Path.Combine(Path.GetTempPath(), "product-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (args.Length != 4) throw new ArgumentException("Both versions of each fixture DLL are required.");
            byte[] module = File.ReadAllBytes(args[0]), newerModule = File.ReadAllBytes(args[1]);
            byte[] blackjackModule = File.ReadAllBytes(args[2]), newerBlackjackModule = File.ReadAllBytes(args[3]);
            Version baseline = new Version("1.29.0");
            Version checkedVersion = null; int checks = 0;
            ProductSelection current = ProductUpdateStore.CheckAndInstall(root, baseline,
                delegate(Version version) { checkedVersion = version; checks++; return null; },
                delegate(UpdateRelease release) { throw new Exception("Unexpected download"); });
            Check(current.AssemblyBytes == null && current.Version == baseline && checks == 1 && checkedVersion == baseline,
                "a first launch checks and falls back to its embedded baseline when no release is newer");
            UpdateRelease good = Release(new Version("1.30.0"), module);
            bool contractRejected = false;
            try
            {
                ProductUpdateStore.CheckAndInstall(root, baseline, delegate(Version v) { return good; },
                    delegate(UpdateRelease r) { return module; },
                    delegate(byte[] b, Version v) { throw new InvalidOperationException("incompatible contract"); });
            }
            catch (InvalidOperationException) { contractRejected = true; }
            Check(contractRejected && !File.Exists(Path.Combine(root, "Products", "rmfish", "installed.txt")),
                "an incompatible module contract is rejected before the installed pointer changes");
            current = ProductUpdateStore.CheckAndInstall(root, baseline,
                delegate(Version version) { checks++; return good; }, delegate(UpdateRelease release) { return module; });
            Check(current.Version == good.Version && Hash(current.AssemblyBytes) == good.Sha256,
                "a verified newer module is prepared without rebuilding the loader");
            string directory = Path.Combine(root, "Products", "rmfish");
            string manifest = Path.Combine(directory, "installed.txt");
            Check(current.HasPendingInstallation && !File.Exists(manifest),
                "a prepared module cannot replace the installed pointer before its window succeeds");
            current.CommitInstallation();
            Check(!current.HasPendingInstallation && File.Exists(manifest) && File.ReadAllText(manifest).Contains(good.Sha256),
                "successful activation atomically records the version and digest");
            string saved = File.ReadAllText(manifest);
            UpdateRelease newer = Release(new Version("1.31.0"), newerModule);
            ProductSelection candidate = ProductUpdateStore.CheckAndInstall(root, baseline,
                delegate(Version version) { return newer; }, delegate(UpdateRelease release) { return newerModule; });
            Check(candidate.HasPendingInstallation && File.ReadAllText(manifest) == saved,
                "preparing a later version preserves the last working pointer until its window opens");
            // Simulate a constructor or Show failure: do not commit the candidate.
            ProductSelection retained = ProductUpdateStore.CheckAndInstall(root, baseline,
                delegate(Version version) { return null; }, delegate(UpdateRelease release) { return newerModule; });
            Check(retained.Version == good.Version && Hash(retained.AssemblyBytes) == good.Sha256,
                "failed activation keeps the last working version for the next launch");
            current = ProductUpdateStore.CheckAndInstall(root, baseline,
                delegate(Version version) { checkedVersion = version; checks++; return null; },
                delegate(UpdateRelease release) { throw new Exception("Unexpected download"); });
            Check(checks == 3 && checkedVersion == good.Version && Hash(current.AssemblyBytes) == good.Sha256,
                "every launch checks again and reloads the verified local module");
            current = ProductUpdateStore.CheckAndInstall(root, baseline,
                delegate(Version version) { throw new IOException("network unavailable"); },
                delegate(UpdateRelease release) { throw new Exception("Unexpected download"); });
            Check(current.Version == good.Version && current.Notice != null && Hash(current.AssemblyBytes) == good.Sha256,
                "a failed metadata check reports offline use of the already stored module");
            bool refused = false;
            try
            {
                UpdateRelease bad = Release(new Version("1.31.0"), module); bad.Sha256 = new string('0', 64);
                ProductUpdateStore.CheckAndInstall(root, baseline, delegate(Version v) { return bad; }, delegate(UpdateRelease r) { return module; });
            }
            catch (InvalidDataException) { refused = true; }
            Check(refused && File.ReadAllText(manifest) == saved, "hash mismatch never changes the previous installed pointer");
            refused = false;
            try
            {
                UpdateRelease bad = Release(new Version("1.31.0"), module);
                ProductUpdateStore.CheckAndInstall(root, baseline, delegate(Version v) { return bad; }, delegate(UpdateRelease r) { return module; });
            }
            catch (InvalidDataException) { refused = true; }
            Check(refused && File.ReadAllText(manifest) == saved, "the module identity/version must match its tag before committing");
            refused = false;
            try
            {
                UpdateRelease bad = Release(new Version("1.31.0"), module); bad.AssetName = "../../evil.dll";
                ProductUpdateStore.CheckAndInstall(root, baseline, delegate(Version v) { return bad; }, delegate(UpdateRelease r) { return module; });
            }
            catch (InvalidDataException) { refused = true; }
            Check(refused && File.ReadAllText(manifest) == saved, "arbitrary product names and paths are forbidden");

            string blackjackDirectory = Path.Combine(root, "Products", "blackjack");
            string blackjackManifest = Path.Combine(blackjackDirectory, "installed.txt");
            UpdateRelease blackjackGood = BlackjackRelease(new Version("1.30.0"), blackjackModule);
            ProductSelection blackjack = ProductUpdateStore.CheckAndInstall(ProductDefinition.Blackjack, root, baseline,
                delegate(Version v) { return blackjackGood; }, delegate(UpdateRelease r) { return blackjackModule; }, null);
            Check(blackjack.HasPendingInstallation && !File.Exists(blackjackManifest) && File.ReadAllText(manifest) == saved,
                "BlackJack Helper stages in its own directory without changing RMFish");
            blackjack.CommitInstallation();
            string blackjackSaved = File.ReadAllText(blackjackManifest);
            Check(blackjackSaved.Contains(blackjackGood.Sha256) && File.ReadAllText(manifest) == saved,
                "BlackJack Helper commits its own independent pointer");
            UpdateRelease blackjackNewer = BlackjackRelease(new Version("1.31.0"), newerBlackjackModule);
            ProductSelection blackjackCandidate = ProductUpdateStore.CheckAndInstall(ProductDefinition.Blackjack, root, baseline,
                delegate(Version v) { return blackjackNewer; }, delegate(UpdateRelease r) { return newerBlackjackModule; }, null);
            Check(blackjackCandidate.HasPendingInstallation && File.ReadAllText(blackjackManifest) == blackjackSaved,
                "a failed Blackjack window does not replace its working version");
            blackjack = ProductUpdateStore.CheckAndInstall(ProductDefinition.Blackjack, root, baseline,
                delegate(Version v) { throw new IOException("offline"); }, delegate(UpdateRelease r) { return newerBlackjackModule; }, null);
            Check(blackjack.Version == blackjackGood.Version && blackjack.Notice != null && Hash(blackjack.AssemblyBytes) == blackjackGood.Sha256,
                "BlackJack Helper uses its own verified installed version when offline");
            refused = false;
            try
            {
                UpdateRelease wrong = BlackjackRelease(new Version("1.31.0"), newerModule);
                ProductUpdateStore.CheckAndInstall(ProductDefinition.Blackjack, root, baseline,
                    delegate(Version v) { return wrong; }, delegate(UpdateRelease r) { return newerModule; }, null);
            }
            catch (InvalidDataException) { refused = true; }
            Check(refused && File.ReadAllText(blackjackManifest) == blackjackSaved && File.ReadAllText(manifest) == saved,
                "an RMFish assembly cannot masquerade as a Blackjack module");
            refused = false;
            try
            {
                UpdateRelease wrong = BlackjackRelease(new Version("1.31.0"), newerBlackjackModule);
                wrong.Tag = "rmfish-product-v1.31.0";
                ProductUpdateStore.CheckAndInstall(ProductDefinition.Blackjack, root, baseline,
                    delegate(Version v) { return wrong; }, delegate(UpdateRelease r) { return newerBlackjackModule; }, null);
            }
            catch (InvalidDataException) { refused = true; }
            Check(refused && File.ReadAllText(blackjackManifest) == blackjackSaved,
                "a foreign release tag cannot update Blackjack");
            string artifact = Path.Combine(directory, "RMFish-1.30.0-" + good.Sha256 + ".dll");
            File.WriteAllBytes(artifact, new byte[] { 0x4d, 0x5a, 1, 2 });
            refused = false;
            try { ProductUpdateStore.CheckAndInstall(root, baseline, delegate(Version v) { return null; }, delegate(UpdateRelease r) { return module; }); }
            catch (InvalidDataException) { refused = true; }
            Check(refused, "a corrupted cached module is never loaded");
            Console.WriteLine("PASS: " + assertions + " independent product update assertions.");
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
                Console.WriteLine("::notice title=Independent product updates::PASS " + assertions + " assertions.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
                Console.WriteLine("::error title=Independent product updates::" + ex.Message.Replace("%", "%25").Replace("\r", "%0D").Replace("\n", "%0A"));
            return 1;
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (Exception) { } }
    }
}
