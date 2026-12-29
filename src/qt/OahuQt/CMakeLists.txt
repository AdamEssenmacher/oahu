cmake_minimum_required(VERSION 3.24)
project(OahuQt LANGUAGES CXX)

find_package(Qt6 6.8 REQUIRED COMPONENTS Widgets Quick Qml)
add_library(oahu-qt-runtime OBJECT application.cpp model.cpp keyedlist.cpp wire.cpp)
target_include_directories(oahu-qt-runtime PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}")
target_link_libraries(oahu-qt-runtime PUBLIC Qt6::Widgets Qt6::Quick Qt6::Qml)
target_compile_features(oahu-qt-runtime PUBLIC cxx_std_20)
set_target_properties(oahu-qt-runtime PROPERTIES POSITION_INDEPENDENT_CODE ON)

# moc must see the anonymous QObject base in the consuming QML module so
# qmltyperegistrar includes its inheritance in the module's type information.
set_target_properties(oahu-qt-runtime PROPERTIES AUTOMOC OFF)
target_sources(oahu-qt-runtime INTERFACE "${CMAKE_CURRENT_SOURCE_DIR}/model.h")
