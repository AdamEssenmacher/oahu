# TemplateApp.__HOST__

Run these commands from the solution directory. If automatic registration failed, select the correct solution and run `dotnet sln TemplateApp.slnx add TemplateApp.__HOST__/TemplateApp.__HOST__.csproj`.

1. Check the paths to Contracts, Shared and Previews in the new project. Paths start at the host project. Set `OahuVersion` in the solution's `Directory.Build.props` to the version used by your existing projects.
2. Generate the models with `dotnet build TemplateApp.__HOST__ -t:OahuGenerateNative`.
3. Implement each native screen in Screens. Each generated provider names the screen and shows its required signature. The full build needs all these screens.
4. Replace the exception in Startup.cs with your initial view model and contract. Build with `dotnet build TemplateApp.__HOST__`.

The host leaves your existing shared code and other screens intact. See [OAHU](https://github.com/AdamEssenmacher/oahu) for platform setup and preview examples.
