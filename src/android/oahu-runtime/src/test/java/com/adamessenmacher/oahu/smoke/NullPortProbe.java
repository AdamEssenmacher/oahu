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
}
