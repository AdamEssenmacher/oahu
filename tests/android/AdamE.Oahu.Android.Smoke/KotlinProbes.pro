# KotlinProbes calls these classes' static methods by JNI name. The smoke jar and the screens' AAR are not bound, so no
# generated rule keeps them from R8. Whole classes are kept, so a probe added or renamed needs no change here.
-keep class com.adamessenmacher.oahu.smoke.BridgeProbe { public static *; }
-keep class com.adamessenmacher.oahu.smoke.NullPortProbe { public static *; }
-keep class com.adamessenmacher.oahu.screens.SmokeProbe { public static *; }
# SmokeProbe.resolves calls the Compose library's internal registry lookup by reflection, under its own name or the
# name Kotlin gives an internal member.
-keepclassmembers class com.adamessenmacher.oahu.compose.abi.OahuMounts { *** resolve*(long); }
