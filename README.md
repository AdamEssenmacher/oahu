# Oahu

One App, Host-native UIs, for .NET.

Oahu keeps an app's view models in C# and its screens native, in SwiftUI and Jetpack Compose. A generated seam carries state and actions between the two, so neither side is written twice and neither is bound by hand.

Oahu aims to [minimize the cost of the seam](https://github.com/AdamEssenmacher/oahu/blob/main/docs/architecture.md#minimize-the-cost-of-the-seam). A developer should be able to use the same controls, programming patterns and tools they would use to build the screen in a native app.

## First preview

Oahu targets .NET 11, iOS 17+ and Android 9+ (API 28). Preview APIs can change. Use the same preview version for all Oahu packages.

1. Reference `AdamE.Oahu` from a .NET 11 contracts library.
2. Reference that library, `AdamE.Oahu.Build` and the platform host from your app. Follow the [iOS setup guide](https://github.com/AdamEssenmacher/oahu/blob/main/docs/getting-started-ios.md) for `AdamE.Oahu.iOS` or the [Android setup guide](https://github.com/AdamEssenmacher/oahu/blob/main/docs/getting-started-android.md) for `AdamE.Oahu.Android`.
3. Exercise the generated exporter from a [C# test](https://github.com/AdamEssenmacher/oahu/blob/main/docs/getting-started-testing.md) with `AdamE.Oahu.Testing`.

The [reference app](https://github.com/AdamEssenmacher/oahu/tree/main/samples/ReferenceApp) shows how to handle edits, navigation, lists and cancellation in a working planner.

## Documentation

See the [documentation](https://github.com/AdamEssenmacher/oahu/blob/main/docs/index.md).

## License

[MIT](https://github.com/AdamEssenmacher/oahu/blob/main/LICENSE)
