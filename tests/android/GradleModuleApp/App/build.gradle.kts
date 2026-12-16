// The plugins as src/android loads them, in the root project's class loader: the Kotlin plugin among them, so the
// Android plugin compiles with the catalog's Kotlin and not with the older one it depends on.
plugins {
    alias(libs.plugins.android.library) apply false
    alias(libs.plugins.kotlin.jvm) apply false
    alias(libs.plugins.kotlin.compose) apply false
}
