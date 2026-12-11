# KotlinProbes calls these by JNI name. The smoke jar is not bound, so no generated rule keeps them from R8.
-keep class com.adamessenmacher.oahu.smoke.BridgeProbe {
    public static com.adamessenmacher.oahu.abi.OahuPort forwardingPort(com.adamessenmacher.oahu.abi.OahuPort);
    public static void verifyCalls(com.adamessenmacher.oahu.abi.OahuPort);
    public static void verifyReadOnlyMessages(com.adamessenmacher.oahu.abi.OahuPort);
    public static void verifyRejectedBatch(com.adamessenmacher.oahu.abi.OahuPort);
}
-keep class com.adamessenmacher.oahu.smoke.NullPortProbe {
    public static void connectNull(com.adamessenmacher.oahu.abi.OahuPort);
    public static void runNull(com.adamessenmacher.oahu.abi.OahuPort);
}
