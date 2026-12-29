cmake_minimum_required(VERSION 3.24)
project(OahuAlerts LANGUAGES CXX)

find_package(Qt6 6.8 REQUIRED COMPONENTS Widgets Qml Quick QuickControls2)
qt_standard_project_setup(REQUIRES 6.8)
add_subdirectory(../../../src/qt/OahuQt runtime)

qt_add_library(oahu-qt SHARED)
qt_add_qml_module(oahu-qt URI OahuAlerts NO_PLUGIN
    OUTPUT_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}/OahuAlerts"
    SOURCES screens.cpp "${GENERATED}/ControlsViewModel.h"
    QML_FILES Alerts.qml)
target_include_directories(oahu-qt PRIVATE "${GENERATED}")
target_link_libraries(oahu-qt PRIVATE oahu-qt-runtime Qt6::QuickControls2)

oahu_add_preview(preview.cpp)
