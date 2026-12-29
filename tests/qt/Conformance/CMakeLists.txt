cmake_minimum_required(VERSION 3.24)
project(OahuConformance LANGUAGES CXX)

find_package(Qt6 6.8 REQUIRED COMPONENTS Widgets Qml Quick Test)
qt_standard_project_setup(REQUIRES 6.8)
add_subdirectory(../../../src/qt/OahuQt runtime)

set(model "${GENERATED}/SessionViewModel.h")
qt_add_library(oahu-qt SHARED)
qt_add_qml_module(oahu-qt URI OahuConformance NO_PLUGIN
    DEPENDENCIES QtQml.Models
    OUTPUT_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}/OahuConformance"
    SOURCES screens.cpp "${model}"
    QML_FILES Probe.qml)
target_include_directories(oahu-qt PRIVATE "${GENERATED}")
target_link_libraries(oahu-qt PRIVATE oahu-qt-runtime Qt6::Core)

add_executable(wire-vectors vectors.cpp)
target_link_libraries(wire-vectors PRIVATE oahu-qt-runtime)

add_executable(sessions sessions.cpp "${model}")
target_include_directories(sessions PRIVATE "${GENERATED}")
target_link_libraries(sessions PRIVATE oahu-qt-runtime Qt6::Test)
