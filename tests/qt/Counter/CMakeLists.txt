cmake_minimum_required(VERSION 3.24)
project(OahuCounter LANGUAGES CXX)

find_package(Qt6 6.8 REQUIRED COMPONENTS Widgets Qml Quick QuickControls2 Test)
qt_standard_project_setup(REQUIRES 6.8)
add_subdirectory(../../../src/qt/OahuQt runtime)

qt_add_library(oahu-qt SHARED)
qt_add_qml_module(oahu-qt URI OahuCounter NO_PLUGIN
    OUTPUT_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}/managed/OahuCounter"
    SOURCES screens.cpp "${GENERATED}/CounterViewModel.h"
    QML_FILES Main.qml)
target_include_directories(oahu-qt PRIVATE "${GENERATED}")
target_link_libraries(oahu-qt PRIVATE oahu-qt-runtime Qt6::QuickControls2 Qt6::Test)

qt_add_executable(native-counter native.cpp)
# Kirigami is a runtime QML import from the distribution's shared Qt installation.
qt_add_qml_module(native-counter URI OahuCounter NO_IMPORT_SCAN
    OUTPUT_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}/native/OahuCounter"
    SOURCES native.h
    QML_FILES Main.qml)
target_link_libraries(native-counter PRIVATE Qt6::Widgets Qt6::Quick Qt6::QuickControls2 Qt6::Test)
target_compile_features(native-counter PRIVATE cxx_std_20)

add_executable(integer-vectors integers.cpp)
target_include_directories(integer-vectors PRIVATE ../../../src/qt/OahuQt)
target_compile_features(integer-vectors PRIVATE cxx_std_20)
target_link_libraries(integer-vectors PRIVATE Qt6::Core)
