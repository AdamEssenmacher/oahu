# The Android host looks up these types and methods by their JNI names.
-keep interface com.adamessenmacher.oahu.abi.OahuScreenHandle {
    public android.view.View getView();
    public void close();
}
-keep class com.adamessenmacher.oahu.abi.OahuMounts {
    public static long register(com.adamessenmacher.oahu.abi.OahuScreenHandle);
    public static void unregister(long);
}
