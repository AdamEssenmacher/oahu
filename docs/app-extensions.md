# Show an Oahu screen in an iOS app extension

An app extension runs in a process of its own, inside another app's sheet. An Oahu screen works there as it does in an app: the extension has its own contracts, view model and Swift package, and its principal class creates the screen.

## What is supported

Any extension whose principal class is a view controller is supported, except a keyboard extension.

| Kind | State |
| --- | --- |
| Share extension | Tested. The [reference app's](../samples/ReferenceApp/ShareExtension) is built and published for a device with Native AOT, and a UI test opens it from the share sheet and types in it on a simulator |
| Every other kind with a view controller as its principal class, such as an action extension with a user interface, but not a keyboard | Supported by that rule, and not tested |
| Keyboard extensions, though their principal class is a view controller (`UIInputViewController`); widgets; notification service extensions | Not supported |

No signed extension has been checked on a phone as part of the release checks. The [phone build](release.md) of the reference app leaves its extension out.

## Add an extension

The reference app's [share extension](../samples/ReferenceApp/ShareExtension) is a complete example. It has these parts:

1. **A contracts project of its own**, [ShareContracts](../samples/ReferenceApp/ShareContracts/ShareContracts.csproj). A Swift package needs a screen for every contract its project can see, so an extension that referenced the app's contracts would need all of the app's screens.
2. **The extension's project**, [ShareExtension.csproj](../samples/ReferenceApp/ShareExtension/ShareExtension.csproj): `OutputType` is `Library`, `IsAppExtension` is `true`, and `ApplicationId` starts with the app's. It references `AdamE.Oahu.iOS` without `PrivateAssets`, and `AdamE.Oahu.Build`, both at the app's version.
3. **A Swift package of its own**, [ShareScreens](../samples/ReferenceApp/ShareExtension/ShareScreens/Package.swift), named in the `OahuSwiftPackage` property by its folder, relative to the extension's project, with no platform condition. In the packages published on NuGet.org as `0.1.0-preview.1` it is an item, as [the iOS guide](getting-started-ios.md#create-the-projects) says. Its module's name differs from the app's.
4. **An `Info.plist`** whose [`NSExtension`](../samples/ReferenceApp/ShareExtension/Info.plist) entry names the extension point, the principal class, and what the extension accepts.
5. **The principal class**, [ShareViewController](../samples/ReferenceApp/ShareExtension/ShareViewController.cs). In `ViewDidLoad` it calls `OahuScreens.CreateContainer` and adds the container's view controller as its child. That call starts the host, so an extension needs no app delegate. It disposes the container when the request ends, because the system can keep the process and use it for the next share. That is in two places:
   - where the extension completes the request itself, as the sample's Done does, in the completion handler of `CompleteRequest`. The system does not call `ViewDidDisappear` then. `CancelRequest` takes no completion handler, and the sample does not call it: an extension that does disposes the container beside that call, on the main thread, through the same method, which does nothing the second time;
   - in `ViewDidDisappear`, for a sheet the user swipes away, which nothing else reports. A controller presented full screen over this one can also make it disappear, and the request goes on, so the sample checks that `PresentedViewController` is null.

The app then references the extension:

```xml
<ProjectReference Include="../ShareExtension/ShareExtension.csproj" IsAppExtension="true" ExcludeAssets="compile;runtime" />
```

`ExcludeAssets="compile;runtime"` keeps the extension's own references out of the app. Without it NuGet makes them the app's too, and the app generates Swift for the extension's screens, which its package does not have.

The system calls back on its own threads, as when an attachment has loaded. Go back to the main thread before changing a view model's state, as [ShareViewController](../samples/ReferenceApp/ShareExtension/ShareViewController.cs) does with `BeginInvokeOnMainThread`.

Apple marks some API as unavailable in extensions, such as `UIApplication.shared`. The Oahu runtime is built to use none of it, but the build does not refuse it in the extension's own Swift package, so keep it out yourself.

The app and the extension share no memory. Saving something for the app to read needs an App Group, which is outside Oahu and which the example does not use: it drops its note when the sheet closes.

## What the build reports

| ID | In short |
| --- | --- |
| `OAHU263` | The app and the extension have different Oahu runtimes, or the two Oahu packages do not go together. Use one version everywhere. |
| `OAHU264` | The app's and the extension's Swift packages have one module name. |
| `OAHU265` | The extension references `AdamE.Oahu.iOS` with `PrivateAssets`, which keeps the package's build targets from the app. |
| `OAHU266` | The app references the extension without `ExcludeAssets="compile;runtime"`. |

[Diagnostics](diagnostics.md) has each in full, and [In an app's build](architecture.md#in-an-apps-build) says how the extension's frameworks reach the app. An app with an extension cannot be built for several runtime identifiers at once: the SDK fails to merge the two apps.

## Text fields

[`OahuSettled`](architecture.md#text-fields-in-swiftui) finds the field being edited differently in an extension, where it cannot ask the application: it follows UIKit's begin-editing and end-editing notifications. That has three limits:

- With two windows, a field the user returns to is not found until it begins editing again.
- A custom `UITextInput`, one that is neither a `UITextField` nor a `UITextView`, is never found.
- When code changes a field's text just as the field takes focus, the field is found at its next change and not at that one.

A field that is not found still shows the value the view model settles on, 50 ms after the last key. Until it is found, its caret can go to the end of the text, and a settled value does not wait for marked text.

## Memory

iOS gives an extension much less memory than an app. In one reading, a Release build of a share extension that showed one Oahu screen of three strings used 10.2 MB, 10.3 MB at its peak, with 109.8 MB still available, so its limit was about 120 MB. That is one reading on one iPhone SE, of an extension with no text field, no images and no data of its own. It is not a promise about another device, iOS version or kind of extension. Measure your own.
