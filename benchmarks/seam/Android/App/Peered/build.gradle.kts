// The Java classes of the peered side. The driver in Screens compiles against them; the app gets them from the binding
// project, which compiles the same sources and binds them.
plugins {
    `java-library`
}

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}
