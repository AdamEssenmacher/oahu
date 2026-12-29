cmake_minimum_required(VERSION 3.24)
project(OahuEditing LANGUAGES CXX)

find_package(Qt6 6.8 REQUIRED COMPONENTS Widgets Qml Quick QuickControls2 Test)
qt_standard_project_setup(REQUIRES 6.8)
add_subdirectory(../../../src/qt/OahuQt runtime)

qt_add_library(oahu-qt SHARED)
qt_add_qml_module(oahu-qt URI OahuEditing NO_PLUGIN
    DEPENDENCIES QtQml.Models QtQuick
    OUTPUT_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}/OahuEditing"
    SOURCES screens.cpp checks.cpp "${GENERATED}/WorkspaceViewModel.h" "${GENERATED}/EditorViewModel.h"
    QML_FILES Workspace.qml Editor.qml)
target_include_directories(oahu-qt PRIVATE "${GENERATED}")
target_link_libraries(oahu-qt PRIVATE oahu-qt-runtime Qt6::QuickControls2 Qt6::Test)
