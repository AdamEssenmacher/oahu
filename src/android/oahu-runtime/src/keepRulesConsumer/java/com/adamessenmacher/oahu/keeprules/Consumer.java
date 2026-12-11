package com.adamessenmacher.oahu.keeprules;

/**
 * The app that the shipped JNI keep rules are checked against. It references nothing in the runtime,
 * so only the rules the runtime JAR ships can keep the interfaces that the managed binding resolves by name.
 */
public final class Consumer {
    private Consumer() {
    }

    public static void main(String[] args) {
        System.out.println("consumer");
    }
}
