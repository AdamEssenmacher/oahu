project('first-screen', 'c', 'vala', meson_version: '>=1.1')

add_project_arguments(meson.get_compiler('c').get_supported_arguments(
    '-Wno-unused-variable', '-Wno-unused-but-set-variable', '-Wno-discarded-qualifiers'), language: 'c')
add_project_arguments('--fatal-warnings', language: 'vala')

fs = import('fs')
models = fs.read(get_option('oahu') / 'models.txt').strip().split('\n')

shared_library('oahu-gtk', 'counter.vala', models, dependencies: dependency('gtk4'))
