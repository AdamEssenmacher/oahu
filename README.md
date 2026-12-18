# Oahu

One App, Host-native UIs, for .NET.

Build the application in C# and write its screens in SwiftUI and Jetpack Compose. Oahu generates the Swift and Kotlin models from a C# contract. This generated seam lets native controls call C# methods and observe state changes.

## Try the planner

On a fresh install, open **Projects → Agenda** in the [reference app](https://github.com/AdamEssenmacher/oahu/tree/main/samples/ReferenceApp). Complete **Check the proof**. The task moves below the open appointments and the remaining work drops from 180 to 120 minutes.

The SwiftUI button and the Compose checkbox both call `model.toggleCompleted(row.key)`. The [shared C# planner](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Shared/Planner/Planner.cs) calculates the workload and flags overlapping appointments. Each screen chooses how to display a conflict, format dates and navigate to a task.

[Compare the two Agenda screens and the C# behind them](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/README.md#one-action-in-two-native-screens) or [run the shared tests without a mobile SDK](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Guides/architecture.md#test-without-a-mobile-sdk).

## First preview

Oahu targets .NET 11, iOS 17+ and Android 9+ (API 28). Preview APIs can change. Use the same preview version for all Oahu packages.

1. Reference `AdamE.Oahu` from a .NET 11 contracts library.
2. Reference that library, `AdamE.Oahu.Build` and the platform host from your app. Follow the [iOS setup guide](https://github.com/AdamEssenmacher/oahu/blob/main/docs/getting-started-ios.md) for `AdamE.Oahu.iOS` or the [Android setup guide](https://github.com/AdamEssenmacher/oahu/blob/main/docs/getting-started-android.md) for `AdamE.Oahu.Android`.
3. Exercise the generated exporter from a [C# test](https://github.com/AdamEssenmacher/oahu/blob/main/docs/getting-started-testing.md) with `AdamE.Oahu.Testing`.

## Documentation

Browse the [guides](https://github.com/AdamEssenmacher/oahu/blob/main/docs/index.md) or read how Oahu aims to [minimize the cost of the seam](https://github.com/AdamEssenmacher/oahu/blob/main/docs/architecture.md#minimize-the-cost-of-the-seam).

## License

[MIT](https://github.com/AdamEssenmacher/oahu/blob/main/LICENSE)
