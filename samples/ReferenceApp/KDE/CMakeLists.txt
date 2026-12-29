cmake_minimum_required(VERSION 3.24)
project(OahuPlanner LANGUAGES CXX)

find_package(Qt6 6.8 REQUIRED COMPONENTS Widgets Qml Quick QuickControls2 Test)
qt_standard_project_setup(REQUIRES 6.8)
add_subdirectory(../../../src/qt/OahuQt runtime)

set(models Gallery TaskDetail Inbox Digest Counter Editing Controls Loads PasswordForm)
foreach(name IN LISTS models)
    list(APPEND headers "${GENERATED}/${name}ViewModel.h")
endforeach()

qt_add_library(oahu-qt SHARED)
qt_add_qml_module(oahu-qt URI OahuPlanner NO_PLUGIN
    DEPENDENCIES QtQml.Models QtQuick
    OUTPUT_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}/OahuPlanner"
    SOURCES screens.cpp checks.cpp tasks.h ${headers}
    QML_FILES Planner.qml Board.qml TaskPage.qml Inbox.qml)
target_include_directories(oahu-qt PRIVATE "${GENERATED}")
target_link_libraries(oahu-qt PRIVATE oahu-qt-runtime Qt6::QuickControls2 Qt6::Test)
