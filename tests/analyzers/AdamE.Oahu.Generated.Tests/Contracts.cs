using AdamE.Oahu;

// Contracts in the places a contract may be declared, with names that are C# keywords. That this project builds, with
// warnings as errors, is the test that their exporters compile in a real build.

/// <summary>An internal contract in the global namespace.</summary>
[OahuContract]
internal interface ISmallViewModel
{
    IOahuState<int> Count { get; }

    void Go();
}

namespace App.Outer
{
    /// <summary>A class that contracts are nested in.</summary>
    public static class Screens
    {
        /// <summary>A contract nested in a public class, whose stream, method and parameter are C# keywords.</summary>
        [OahuContract]
        public interface INestedViewModel
        {
            IOahuState<string> @string { get; }
            IOahuEditable<int> @int { get; }

            void @event(int @class);
        }
    }

    /// <summary>A contract with nothing in it.</summary>
    [OahuContract]
    public interface IEmptyViewModel
    {
    }
}
