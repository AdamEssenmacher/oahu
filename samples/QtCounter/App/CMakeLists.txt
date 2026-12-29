cmake_minimum_required(VERSION 3.24)
project(FirstScreen LANGUAGES CXX)

find_package(Qt6 6.8 REQUIRED COMPONENTS Widgets Qml Quick QuickControls2)
qt_standard_project_setup(REQUIRES 6.8)
add_subdirectory("${OAHU_QT_RUNTIME}" runtime)

qt_add_library(oahu-qt SHARED)
qt_add_qml_module(oahu-qt URI FirstScreen NO_PLUGIN
    OUTPUT_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}/FirstScreen"
    SOURCES screens.cpp "${GENERATED}/CounterViewModel.h"
    QML_FILES Main.qml)
target_include_directories(oahu-qt PRIVATE "${GENERATED}")
target_link_libraries(oahu-qt PRIVATE oahu-qt-runtime Qt6::QuickControls2)
