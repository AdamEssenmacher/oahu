project('oahu-conformance', 'c', 'vala', meson_version: '>=1.1')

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

gio = dependency('gio-2.0')
json = dependency('json-glib-1.0')
shared_library('oahu-gtk', 'screens.vala', models, dependencies: gio)
executable('vectors', 'fixtures.vala', 'vectors.vala', wire, dependencies: json)
executable('sessions', 'fixtures.vala', 'sessions.vala', models, dependencies: json)
