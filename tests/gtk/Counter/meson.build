project('oahu-counter', 'c', 'vala', meson_version: '>=1.1')

# Only valac's generated C needs these exceptions. Keep the Vala checks strict.
add_project_arguments(meson.get_compiler('c').get_supported_arguments(
    '-Wno-unused-variable', '-Wno-unused-but-set-variable', '-Wno-discarded-qualifiers'), language: 'c')
add_project_arguments('--fatal-warnings', language: 'vala')

fs = import('fs')
models = fs.read(get_option('oahu') / 'models.txt').strip().split('\n')
# The wire tests exercise the codec independently of the generated screen types.
foreach source : models
    if fs.name(source) == 'wire.vala'
        wire = source
    endif
endforeach

gtk = [dependency('gtk4'), dependency('libadwaita-1', version: '>=1.4')]
screen = files('window.vala', 'checks.vala')
executable('native-counter', screen, 'native.vala', dependencies: gtk)
shared_library('oahu-gtk', screen, 'screens.vala', models, dependencies: gtk)
executable('wire-integers', 'integers.vala', wire, dependencies: dependency('json-glib-1.0'))
