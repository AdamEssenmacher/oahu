# The Android host looks up these types and methods by their JNI names.
-keep interface com.adamessenmacher.oahu.compose.abi.OahuScreenHandle {
    public android.view.View getView();
    public void close();
}
-keep class com.adamessenmacher.oahu.compose.abi.OahuMounts {
    public static long register(com.adamessenmacher.oahu.compose.abi.OahuScreenHandle);
    public static void unregister(long);
}
# A generated provider is found by its class name and created with its no-argument constructor.
-keep class * implements com.adamessenmacher.oahu.compose.abi.OahuScreenProvider { public <init>(); }
-keep interface com.adamessenmacher.oahu.compose.abi.OahuScreenProvider { public <methods>; }
