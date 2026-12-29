cmake_minimum_required(VERSION 3.24)
project(OahuQt LANGUAGES CXX)

find_package(Qt6 6.8 REQUIRED COMPONENTS Widgets Quick Qml)
add_library(oahu-qt-runtime OBJECT application.cpp model.cpp)
target_include_directories(oahu-qt-runtime PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}")
target_link_libraries(oahu-qt-runtime PUBLIC Qt6::Widgets Qt6::Quick Qt6::Qml)
target_compile_features(oahu-qt-runtime PUBLIC cxx_std_20)
set_target_properties(oahu-qt-runtime PROPERTIES POSITION_INDEPENDENT_CODE ON)
