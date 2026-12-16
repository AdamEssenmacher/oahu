# KotlinProbes calls these classes' static methods by JNI name. The smoke jar and the screens' AAR are not bound, so no
# generated rule keeps them from R8. Whole classes are kept, so a probe added or renamed needs no change here.
-keep class com.adamessenmacher.oahu.smoke.BridgeProbe { public static *; }
-keep class com.adamessenmacher.oahu.smoke.NullPortProbe { public static *; }
-keep class com.adamessenmacher.oahu.screens.SmokeProbe { public static *; }
-keep class com.adamessenmacher.oahu.smoke.AwaitedProbe { public static *; }
# AwaitedProbe holds the port it makes in a field nothing reads, because the connection holds its port weakly. Without
# this rule R8 drops the field and its write, and the port can be collected while a call waits.
-keepclassmembers class com.adamessenmacher.oahu.smoke.AwaitedProbe { private static com.adamessenmacher.oahu.abi.OahuPort logging; }
