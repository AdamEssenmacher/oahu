package com.adamessenmacher.oahu.smoke;

import com.adamessenmacher.oahu.abi.OahuPort;

/** Java can pass null to the JVM interface despite the Kotlin parameter annotations. */
public final class NullPortProbe {
    private NullPortProbe() {}

    public static void connectNull(OahuPort port) {
        port.connect(null);
    }

    public static void runNull(OahuPort port) {
        port.run(0, null);
    }

    /** Runs member 0 awaited with a null argument and answers what the port did. */
    public static boolean runAwaitedNull(OahuPort port) {
        return port.runAwaited(0, 1L, null);
    }
}
