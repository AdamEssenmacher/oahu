using AdamE.Oahu;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using Vectors.Rows;

namespace RegistrationProbe;

internal static class Program
{
    // The linker must discover the generated factory in the contract's assembly through registration alone.
    public static void Run()
    {
        using var loop = new OahuTestLoop();
        using var exporter = OahuExporter.Create<IItemViewModel>(new Model());
        ulong expectedHash = ReadContractHash();
        if (exporter.ContractName != "ItemViewModel" || exporter.ContractHash != expectedHash)
            throw new InvalidOperationException(
                $"Unexpected exporter {exporter.ContractName} {exporter.ContractHash:x16}; expected ItemViewModel {expectedHash:x16}.");

        // The registration's signature, a named argument of the attribute, is kept through trimming.
        var registration = typeof(IItemViewModel).Assembly.GetCustomAttributes(typeof(OahuExporterRegistrationAttribute<IItemViewModel>), false)
            .Cast<OahuExporterRegistrationAttribute<IItemViewModel>>().Single();
        string expectedSignature = ReadResource("ContractSignature").TrimEnd('\n');
        if (registration.Signature != expectedSignature)
            throw new InvalidOperationException($"Unexpected signature '{registration.Signature}'; expected '{expectedSignature}'.");
    }

    private static ulong ReadContractHash() =>
        ulong.Parse(ReadResource("ContractHash").Trim(), System.Globalization.NumberStyles.HexNumber);

    private static string ReadResource(string name)
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The probe has no {name} resource.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

#if !ANDROID
    public static void Main()
    {
#if IOS
        Console.WriteLine($"Running registration on iOS {UIKit.UIDevice.CurrentDevice.SystemVersion}.");
#endif
        try
        {
            Run();
        }
        catch (Exception failure)
        {
            // The iOS simulator runner reads the console and ends at a FAIL line. The exit code still reports it.
            Console.WriteLine("FAIL " + failure);
            throw;
        }
        Console.WriteLine("PASS registered ItemViewModel");
    }
#endif

    private sealed class Model : IItemViewModel
    {
        public IOahuState<Item> Item { get; } = new StateSource<Item>(new Item("item"));
        public IOahuState<ItemRow> Row { get; } = new StateSource<ItemRow>(new ItemRow("row"));
    }
}

#if ANDROID
[Android.App.Activity(Name = "com.adamessenmacher.oahu.registrationprobe.Main", MainLauncher = true, Exported = true)]
public sealed class ProbeActivity : Android.App.Activity
{
    protected override void OnCreate(Android.OS.Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        try
        {
            Program.Run();
        }
        catch (Exception failure)
        {
            // The CI runner ends at a FAIL line without waiting to see the process exit. The crash still follows.
            Android.Util.Log.Error("OahuRegistration", "FAIL " + failure);
            throw;
        }
        Android.Util.Log.Info("OahuRegistration", "PASS registered ItemViewModel");
        Finish();
    }
}
#endif
