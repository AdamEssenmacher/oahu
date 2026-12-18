package com.adamessenmacher.testreader;

import android.app.Activity;
import android.app.Instrumentation;
import android.app.UiAutomation;
import android.graphics.Rect;
import android.os.Bundle;
import android.util.Xml;
import android.view.accessibility.AccessibilityNodeInfo;
import java.io.IOException;
import java.io.StringWriter;
import java.util.concurrent.TimeoutException;
import org.xmlpull.v1.XmlSerializer;

/** API 28's shell dump waits a full second for idle, longer than the text cursor blink interval. */
public final class Snapshot extends Instrumentation {
    @Override public void onCreate(Bundle arguments) {
        start();
    }

    @Override public void onStart() {
        UiAutomation automation = getUiAutomation();
        try {
            automation.waitForIdle(200, 3000);
        } catch (TimeoutException ignored) {
            // An animated screen can still supply a valid snapshot.
        }
        try {
            StringWriter text = new StringWriter();
            XmlSerializer xml = Xml.newSerializer();
            xml.setOutput(text);
            xml.startTag(null, "hierarchy");
            visit(xml, automation.getRootInActiveWindow());
            xml.endTag(null, "hierarchy");
            xml.flush();
            Bundle result = new Bundle();
            result.putString(REPORT_KEY_STREAMRESULT, text.toString());
            finish(Activity.RESULT_OK, result);
        } catch (IOException failure) {
            throw new IllegalStateException(failure);
        }
    }

    private static String value(CharSequence text) {
        return text == null ? "" : text.toString();
    }

    private static void visit(XmlSerializer xml, AccessibilityNodeInfo node) throws IOException {
        if (node == null || !"com.adamessenmacher.referenceapp".equals(value(node.getPackageName()))) return;
        if (node.isVisibleToUser()) {
            Rect bounds = new Rect();
            node.getBoundsInScreen(bounds);
            xml.startTag(null, "node");
            xml.attribute(null, "package", value(node.getPackageName()));
            xml.attribute(null, "class", value(node.getClassName()));
            xml.attribute(null, "text", node.isPassword() ? "" : value(node.getText()));
            xml.attribute(null, "content-desc", value(node.getContentDescription()));
            xml.attribute(null, "focused", Boolean.toString(node.isFocused()));
            xml.attribute(null, "selected", Boolean.toString(node.isSelected()));
            xml.attribute(null, "bounds", bounds.toShortString());
        }
        for (int i = 0; i < node.getChildCount(); i++) visit(xml, node.getChild(i));
        if (node.isVisibleToUser()) xml.endTag(null, "node");
    }
}
