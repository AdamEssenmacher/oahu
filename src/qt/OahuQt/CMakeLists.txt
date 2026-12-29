cmake_minimum_required(VERSION 3.24)
project(OahuQt LANGUAGES CXX)

find_package(Qt6 6.8 REQUIRED COMPONENTS Widgets Quick Qml)
add_library(oahu-qt-runtime OBJECT application.cpp model.cpp mount.cpp textbinding.cpp keyedlist.cpp wire.cpp)
target_include_directories(oahu-qt-runtime PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}")
target_link_libraries(oahu-qt-runtime PUBLIC Qt6::Widgets Qt6::Quick Qt6::Qml)
target_compile_features(oahu-qt-runtime PUBLIC cxx_std_20)
set_target_properties(oahu-qt-runtime PROPERTIES POSITION_INDEPENDENT_CODE ON)

# moc must see the anonymous QObject base in the consuming QML module so
# qmltyperegistrar includes its inheritance in the module's type information.
set_target_properties(oahu-qt-runtime PROPERTIES AUTOMOC OFF)
target_sources(oahu-qt-runtime INTERFACE
    "${CMAKE_CURRENT_SOURCE_DIR}/model.h"
    "${CMAKE_CURRENT_SOURCE_DIR}/mount.h"
    "${CMAKE_CURRENT_SOURCE_DIR}/textbinding.h")

# The preview links the same QML resources and registered types as the app.
# Only the separate executable sees the captured catalogs.
if(OAHU_QT_PREVIEWS AND CMAKE_BUILD_TYPE STREQUAL "Debug")
    add_custom_target(oahu-qt-previews)
elseif(EXISTS "${CMAKE_BINARY_DIR}/oahu-qt-preview.built")
    # MSBuild's incremental clean only covers obj and bin. Retire our own
    # executable in a custom build directory when captures are turned off.
    file(REMOVE "${CMAKE_BINARY_DIR}/oahu-qt-preview" "${CMAKE_BINARY_DIR}/oahu-qt-preview.built")
endif()

function(oahu_add_preview)
    if(NOT TARGET oahu-qt-previews)
        return()
    endif()
    qt_add_executable(oahu-qt-preview ${ARGN})
    set_target_properties(oahu-qt-preview PROPERTIES
        RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}" BUILD_RPATH_USE_ORIGIN ON)
    add_custom_command(TARGET oahu-qt-preview POST_BUILD
        COMMAND "${CMAKE_COMMAND}" -E touch "${CMAKE_BINARY_DIR}/oahu-qt-preview.built"
        BYPRODUCTS "${CMAKE_BINARY_DIR}/oahu-qt-preview.built" VERBATIM)
    target_compile_definitions(oahu-qt-preview PRIVATE OAHU_QT_PREVIEWS)
    target_compile_features(oahu-qt-preview PRIVATE cxx_std_20)
    target_include_directories(oahu-qt-preview PRIVATE "${GENERATED}" "${CMAKE_CURRENT_FUNCTION_LIST_DIR}")
    target_link_libraries(oahu-qt-preview PRIVATE oahu-qt Qt6::Widgets Qt6::Quick Qt6::Qml)
    add_dependencies(oahu-qt-previews oahu-qt-preview)
endfunction()
