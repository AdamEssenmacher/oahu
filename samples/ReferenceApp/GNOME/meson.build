project('oahu-planner', 'c', 'vala', meson_version: '>=1.1')

# Only valac's generated C needs these exceptions. Keep the Vala checks strict.
add_project_arguments(meson.get_compiler('c').get_supported_arguments(
    '-Wno-unused-variable', '-Wno-unused-but-set-variable', '-Wno-discarded-qualifiers'), language: 'c')
add_project_arguments('--fatal-warnings', language: 'vala')

fs = import('fs')
models = fs.read(get_option('oahu') / 'models.txt').strip().split('\n')

gtk = [dependency('gtk4', version: '>=4.12'), dependency('libadwaita-1', version: '>=1.5')]
shared_library('oahu-gtk', 'screens.vala', 'window.vala', 'board.vala', 'detail.vala',
    'inbox.vala', 'checks.vala', models, dependencies: gtk)
