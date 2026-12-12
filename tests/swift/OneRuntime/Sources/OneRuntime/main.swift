import Foundation
import ObjectiveC
import OahuRuntime
import OahuSwiftUI

// Each loaded image that defines the class, by its Objective-C name. Two would mean two runtimes, with two class
// objects for one type.
func images(defining type: AnyClass) -> [String] {
    let name = NSStringFromClass(type)
    var found: [String] = []
    var imageCount: UInt32 = 0
    let imageNames = objc_copyImageNames(&imageCount)
    defer { free(imageNames) }
    for image in UnsafeBufferPointer(start: imageNames, count: Int(imageCount)) {
        var classCount: UInt32 = 0
        guard let classNames = objc_copyClassNamesForImage(image, &classCount) else { continue }
        defer { free(classNames) }
        if UnsafeBufferPointer(start: classNames, count: Int(classCount)).contains(where: { String(cString: $0) == name }) {
            found.append(String(cString: image))
        }
    }
    return found
}

// Loads the SwiftUI library, as an app that shows a screen does.
let screenImages = images(defining: OahuScreen.self)
let runtimeImages = images(defining: OahuConnection.self)
print("OahuScreen is defined in \(screenImages)")
print("OahuConnection is defined in \(runtimeImages)")
guard screenImages.count == 1, runtimeImages.count == 1, runtimeImages != screenImages,
      runtimeImages[0].hasSuffix("libOahuRuntime.dylib") else {
    print("FAIL: the app does not have exactly one runtime, apart from the SwiftUI library.")
    exit(1)
}
print("PASS: one runtime")
